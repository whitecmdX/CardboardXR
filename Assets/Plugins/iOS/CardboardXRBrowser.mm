#import <Foundation/Foundation.h>
#import <UIKit/UIKit.h>
#import <WebKit/WebKit.h>
#include <unordered_map>
#include <vector>

extern "C" UIView *UnityGetGLView();
extern "C" void UnitySendMessage(const char *objectName, const char *methodName, const char *message);

struct CBWebViewState {
    __strong WKWebView *webView;
    __strong id<WKNavigationDelegate> navigationDelegate;
    __strong id<WKScriptMessageHandler> scriptHandler;
    __strong NSString *unityObjectName;
    int width;
    int height;
    int version;
    bool snapshotPending;
    bool loaded;
    int snapshotAttempts;
    std::vector<uint8_t> rgba;

    CBWebViewState(WKWebView *view, int w, int h)
        : webView(view), navigationDelegate(nil), unityObjectName(nil), width(w), height(h), version(0),
          snapshotPending(false), loaded(false), snapshotAttempts(0), rgba((size_t)w * h * 4, 0) {}
};

static std::unordered_map<int, CBWebViewState *> s_Views;
static int s_NextHandle = 1;

extern "C" void CBWebViewRequestSnapshot(int handle);
static void CBWebViewInjectText(int handle, NSString *value, BOOL password);
extern "C" void CBWebViewResolveVideo(int handle, const char *videoId);

static CBWebViewState *ViewFor(int handle) {
    auto found = s_Views.find(handle);
    return found == s_Views.end() ? nullptr : found->second;
}

static void NotifyUnity(CBWebViewState *state, const char *method, NSString *message) {
    if (!state || !state->unityObjectName.length)
        return;
    const char *name = state->unityObjectName.UTF8String;
    const char *value = message ? message.UTF8String : "";
    UnitySendMessage(name, method, value);
}

// Relays the page's own messages to Unity: tapping a text box on the page asks for the keyboard.
@interface CBScriptHandler : NSObject <WKScriptMessageHandler>
@property(nonatomic, assign) int handle;
@end

@implementation CBScriptHandler
- (void)userContentController:(WKUserContentController *)userContentController
      didReceiveScriptMessage:(WKScriptMessage *)message {
    if (![message.body isKindOfClass:[NSString class]])
        return;
    if ([message.body isEqualToString:@"field"]) {
        NotifyUnity(ViewFor(self.handle), "OnFieldTapped", @"");
        return;
    }
    // The page's fetch() has a real Safari TLS fingerprint, so stream resolution that Unity's own
    // requests (which some CDNs fingerprint-block) cannot do, it can.
    if (![message.body hasPrefix:@"{"])
        return;
    NSDictionary *json = [NSJSONSerialization JSONObjectWithData:[message.body dataUsingEncoding:NSUTF8StringEncoding]
                                                         options:0 error:nil];
    if (![json isKindOfClass:[NSDictionary class]])
        return;
    if ([json[@"t"] isEqualToString:@"video"]) {
        NSString *joined = [json[@"urls"] componentsJoinedByString:@"\n"];
        NotifyUnity(ViewFor(self.handle), "OnVideoResolved", joined);
    } else if ([json[@"t"] isEqualToString:@"video-fail"]) {
        NotifyUnity(ViewFor(self.handle), "OnVideoFailed", @"");
    }
}
@end

@interface CBWebViewNavigationDelegate : NSObject <WKNavigationDelegate>
@property(nonatomic, assign) int handle;
- (void)report:(NSError *)error;
@end

@implementation CBWebViewNavigationDelegate
- (void)webView:(WKWebView *)webView didStartProvisionalNavigation:(WKNavigation *)navigation {
    CBWebViewState *state = ViewFor(self.handle);
    if (state) {
        state->loaded = false;
        state->snapshotAttempts = 0;
        NotifyUnity(state, "OnBrowserStatus", @"Loading page…");
    }
}
- (void)webView:(WKWebView *)webView didFinishNavigation:(WKNavigation *)navigation {
    CBWebViewState *state = ViewFor(self.handle);
    if (!state) return;
    state->loaded = true;
    NotifyUnity(state, "OnBrowserStatus", @"Page loaded");
    NotifyUnity(state, "OnBrowserUrlChanged", webView.URL.absoluteString ?: @"");
    CBWebViewRequestSnapshot(self.handle);
}
- (void)webView:(WKWebView *)webView didFailProvisionalNavigation:(WKNavigation *)navigation withError:(NSError *)error {
    [self report:error];
}
- (void)webView:(WKWebView *)webView didFailNavigation:(WKNavigation *)navigation withError:(NSError *)error {
    [self report:error];
}
- (void)report:(NSError *)error {
    CBWebViewState *state = ViewFor(self.handle);
    if (!state) return;
    state->loaded = true;
    NSString *message = error.localizedDescription ?: @"Unknown browser error";
    NotifyUnity(state, "OnBrowserStatus", [@"Page error: " stringByAppendingString:message]);
    CBWebViewRequestSnapshot(self.handle);
}
- (void)webViewWebContentProcessDidTerminate:(WKWebView *)webView {
    CBWebViewState *state = ViewFor(self.handle);
    if (state)
        NotifyUnity(state, "OnBrowserStatus", @"Web page stopped; reload it");
}
@end

extern "C" int CBWebViewCreate(int width, int height, const char *url, const char *unityObjectName) {
    __block int handle = 0;
    void (^create)(void) = ^{
        int newHandle = s_NextHandle++;
        WKWebViewConfiguration *configuration = [[WKWebViewConfiguration alloc] init];
        configuration.allowsInlineMediaPlayback = YES;
        if (@available(iOS 10.0, *))
            configuration.mediaTypesRequiringUserActionForPlayback = WKAudiovisualMediaTypeNone;
        CBScriptHandler *scriptHandler = [[CBScriptHandler alloc] init];
        scriptHandler.handle = newHandle;
        [configuration.userContentController addScriptMessageHandler:scriptHandler name:@"cb"];
        WKWebView *webView = [[WKWebView alloc] initWithFrame:CGRectMake(0, 0, width, height)
                                                configuration:configuration];
        webView.opaque = YES;
        webView.userInteractionEnabled = NO;
        webView.backgroundColor = UIColor.whiteColor;
        webView.scrollView.contentInsetAdjustmentBehavior = UIScrollViewContentInsetAdjustmentNever;
        webView.scrollView.bounces = NO;
        webView.allowsBackForwardNavigationGestures = NO;
        UIView *unity = UnityGetGLView();
        if (!unity) {
            NSLog(@"[Browser] Unity render view was unavailable");
            return;
        }
        // Keep the web view in the layer tree at full visibility, but behind Unity's opaque render
        // view: since iOS 17 snapshotting a web view hidden with alpha 0 returns only its background
        // colour, while a view that is merely covered still paints and snapshots correctly.
        UIView *host = unity.superview ?: unity;
        [host insertSubview:webView atIndex:0];
        CBWebViewState *state = new CBWebViewState(webView, width, height);
        state->unityObjectName = unityObjectName ? [NSString stringWithUTF8String:unityObjectName] : @"";
        state->scriptHandler = scriptHandler;
        handle = newHandle;
        s_Views[handle] = state;
        CBWebViewNavigationDelegate *delegate = [[CBWebViewNavigationDelegate alloc] init];
        delegate.handle = handle;
        state->navigationDelegate = delegate;
        webView.navigationDelegate = delegate;
        NSString *value = url ? [NSString stringWithUTF8String:url] : @"https://www.youtube.com";
        NotifyUnity(state, "OnBrowserStatus", @"Connecting to website…");
        [webView loadRequest:[NSURLRequest requestWithURL:[NSURL URLWithString:value]]];
    };
    if ([NSThread isMainThread]) create(); else dispatch_sync(dispatch_get_main_queue(), create);
    return handle;
}

extern "C" void CBWebViewPromptAddress(int handle, const char *currentUrl) {
    void (^prompt)(void) = ^{
        CBWebViewState *state = ViewFor(handle);
        if (!state) return;
        UIView *unity = UnityGetGLView();
        UIViewController *presenter = unity.window.rootViewController;
        while (presenter.presentedViewController)
            presenter = presenter.presentedViewController;
        if (!presenter) {
            NotifyUnity(state, "OnBrowserStatus", @"Could not open the address keyboard");
            return;
        }

        UIAlertController *alert = [UIAlertController alertControllerWithTitle:@"Open website"
            message:@"Enter a URL or search phrase" preferredStyle:UIAlertControllerStyleAlert];
        [alert addTextFieldWithConfigurationHandler:^(UITextField *field) {
            field.text = currentUrl ? [NSString stringWithUTF8String:currentUrl] : @"https://www.youtube.com";
            field.keyboardType = UIKeyboardTypeURL;
            field.autocapitalizationType = UITextAutocapitalizationTypeNone;
            field.autocorrectionType = UITextAutocorrectionTypeNo;
            field.clearButtonMode = UITextFieldViewModeWhileEditing;
            field.returnKeyType = UIReturnKeyGo;
        }];
        [alert addAction:[UIAlertAction actionWithTitle:@"Cancel" style:UIAlertActionStyleCancel handler:nil]];
        [alert addAction:[UIAlertAction actionWithTitle:@"Go" style:UIAlertActionStyleDefault handler:^(UIAlertAction *action) {
            CBWebViewState *current = ViewFor(handle);
            if (!current) return;
            NSString *value = [alert.textFields.firstObject.text stringByTrimmingCharactersInSet:
                [NSCharacterSet whitespaceAndNewlineCharacterSet]];
            if (value.length)
                UnitySendMessage(current->unityObjectName.UTF8String, "OnAddressSubmitted", value.UTF8String);
        }]];
        [presenter presentViewController:alert animated:YES completion:nil];
    };
    if ([NSThread isMainThread]) prompt(); else dispatch_async(dispatch_get_main_queue(), prompt);
}

// Asks one Piped instance for the video's streams and reports the playable URLs on success; on
// failure walks down the instance list. Runs on the native NSURLSession stack, whose TLS
// fingerprint no CDN flags (Unity's own requests get fingerprint-blocked) and which page
// Content-Security-Policies cannot touch (in-page fetch() is blocked by youtube.com's CSP).
static void CBResolveWithApi(int handle, NSArray<NSString *> *apis, NSUInteger index, NSString *videoId) {
    CBWebViewState *state = ViewFor(handle);
    if (!state) return;
    if (index >= apis.count) {
        NotifyUnity(state, "OnVideoFailed", @"");
        return;
    }
    NotifyUnity(state, "OnBrowserStatus",
                [NSString stringWithFormat:@"Asking stream source %lu of %lu…",
                 (unsigned long)(index + 1), (unsigned long)apis.count]);
    NSMutableURLRequest *request = [NSMutableURLRequest requestWithURL:
        [NSURL URLWithString:[NSString stringWithFormat:@"%@/streams/%@", apis[index], videoId]]];
    request.timeoutInterval = 12;
    [request setValue:@"Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 "
        @"(KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1" forHTTPHeaderField:@"User-Agent"];
    [[[NSURLSession sharedSession] dataTaskWithRequest:request
        completionHandler:^(NSData *data, NSURLResponse *response, NSError *error) {
            dispatch_async(dispatch_get_main_queue(), ^{
                CBWebViewState *current = ViewFor(handle);
                if (!current) return;
                NSDictionary *json = data ? [NSJSONSerialization JSONObjectWithData:data options:0 error:nil] : nil;
                NSMutableArray<NSDictionary *> *muxed = [NSMutableArray array];
                if ([json[@"videoStreams"] isKindOfClass:[NSArray class]]) {
                    for (NSDictionary *stream in json[@"videoStreams"]) {
                        if (![stream isKindOfClass:[NSDictionary class]]) continue;
                        if ([stream[@"videoOnly"] boolValue]) continue;
                        NSString *u = stream[@"url"];
                        if (![u isKindOfClass:[NSString class]] || !u.length) continue;
                        // Quality strings look like "360p" or "720p60".
                        int q = 0;
                        NSString *quality = stream[@"quality"];
                        if ([quality isKindOfClass:[NSString class]])
                            for (NSUInteger i = 0; i < quality.length; i++) {
                                unichar c = [quality characterAtIndex:i];
                                if (c >= '0' && c <= '9') q = q * 10 + (c - '0');
                                else if (q) break;
                            }
                        [muxed addObject:@{@"u": u, @"q": @(q)}];
                    }
                    [muxed sortUsingComparator:^NSComparisonResult(NSDictionary *a, NSDictionary *b) {
                        return [b[@"q"] compare:a[@"q"]];
                    }];
                }
                NSMutableArray<NSString *> *urls = [NSMutableArray array];
                for (NSDictionary *entry in muxed) [urls addObject:entry[@"u"]];
                if ([json[@"hls"] isKindOfClass:[NSString class]] && [json[@"hls"] length])
                    [urls addObject:json[@"hls"]];
                if (urls.count) {
                    NotifyUnity(current, "OnVideoResolved", [urls componentsJoinedByString:@"\n"]);
                    return;
                }
                CBResolveWithApi(handle, apis, index + 1, videoId);
            });
        }] resume];
}

extern "C" void CBWebViewResolveVideo(int handle, const char *videoId) {
    void (^resolve)(void) = ^{
        CBWebViewState *state = ViewFor(handle);
        if (!state) return;
        NSMutableCharacterSet *allowed = [NSMutableCharacterSet alphanumericCharacterSet];
        [allowed addCharactersInString:@"-_"];
        NSString *vid = [[NSString stringWithUTF8String:videoId ?: ""]
            stringByTrimmingCharactersInSet:[allowed invertedSet]];
        if (!vid.length) return;
        CBResolveWithApi(handle, @[
            @"https://api.piped.private.coffee",
            @"https://pipedapi.kavin.rocks",
            @"https://pipedapi.reallyaweso.me",
            @"https://pipedapi.drgns.space",
            @"https://piped-api.lunar.icu",
        ], 0, vid);
    };
    if ([NSThread isMainThread]) resolve(); else dispatch_async(dispatch_get_main_queue(), resolve);
}

extern "C" void CBWebViewDestroy(int handle) {
    void (^destroy)(void) = ^{
        CBWebViewState *state = ViewFor(handle);
        if (!state) return;
        [state->webView stopLoading];
        [state->webView removeFromSuperview];
        s_Views.erase(handle);
        delete state;
    };
    if ([NSThread isMainThread]) destroy(); else dispatch_sync(dispatch_get_main_queue(), destroy);
}

extern "C" void CBWebViewLoad(int handle, const char *url) {
    NSString *value = url ? [NSString stringWithUTF8String:url] : @"https://www.youtube.com";
    void (^load)(void) = ^{ CBWebViewState *state = ViewFor(handle); if (state) [state->webView loadRequest:[NSURLRequest requestWithURL:[NSURL URLWithString:value]]]; };
    if ([NSThread isMainThread]) load(); else dispatch_async(dispatch_get_main_queue(), load);
}

extern "C" void CBWebViewPromptText(int handle) {
    void (^prompt)(void) = ^{
        CBWebViewState *state = ViewFor(handle);
        if (!state) return;
        UIView *unity = UnityGetGLView();
        UIViewController *presenter = unity.window.rootViewController;
        while (presenter.presentedViewController)
            presenter = presenter.presentedViewController;
        if (!presenter) {
            NotifyUnity(state, "OnBrowserStatus", @"Could not open the keyboard");
            return;
        }
        UIAlertController *alert = [UIAlertController alertControllerWithTitle:@"Type for the page"
            message:@"Tap a box on the page, then type here and send it to that box."
            preferredStyle:UIAlertControllerStyleAlert];
        [alert addTextFieldWithConfigurationHandler:^(UITextField *field) {
            field.placeholder = @"Text (username, search…)";
            field.autocapitalizationType = UITextAutocapitalizationTypeNone;
            field.autocorrectionType = UITextAutocorrectionTypeNo;
        }];
        [alert addTextFieldWithConfigurationHandler:^(UITextField *field) {
            field.placeholder = @"Password";
            field.secureTextEntry = YES;
        }];
        [alert addAction:[UIAlertAction actionWithTitle:@"Cancel" style:UIAlertActionStyleCancel handler:nil]];
        [alert addAction:[UIAlertAction actionWithTitle:@"Send text" style:UIAlertActionStyleDefault handler:^(UIAlertAction *action) {
            CBWebViewInjectText(handle, alert.textFields[0].text ?: @"", NO);
        }]];
        [alert addAction:[UIAlertAction actionWithTitle:@"Send password" style:UIAlertActionStyleDefault handler:^(UIAlertAction *action) {
            CBWebViewInjectText(handle, alert.textFields[1].text ?: @"", YES);
        }]];
        [presenter presentViewController:alert animated:YES completion:nil];
    };
    if ([NSThread isMainThread]) prompt(); else dispatch_async(dispatch_get_main_queue(), prompt);
}

// Puts typed text into the page box the user last tapped. Sets the value through the property's
// own setter and fires input/change, which is what React-based sign-in forms (Instagram and the
// like) listen for.
static void CBWebViewInjectText(int handle, NSString *value, BOOL password) {
    void (^inject)(void) = ^{
        CBWebViewState *state = ViewFor(handle);
        if (!state || !value.length) return;
        NSData *json = [NSJSONSerialization dataWithJSONObject:@[value] options:0 error:nil];
        NSString *encoded = json.length ? [[NSString alloc] initWithData:json encoding:NSUTF8StringEncoding] : @"[\"\"]";
        NSString *script = [NSString stringWithFormat:
            @"(()=>{"
             "const v=%@[0];"
             "let el=(window.__cb&&window.__cb.last&&((window.__cb.last.tagName==='INPUT')||"
             "(window.__cb.last.tagName==='TEXTAREA')||window.__cb.last.isContentEditable))"
             "?window.__cb.last:null;"
             "if(!el){const a=document.activeElement;"
             "if(a&&((a.tagName==='INPUT')||(a.tagName==='TEXTAREA')||a.isContentEditable))el=a;}"
             "if(!el){for(const c of document.querySelectorAll('input,textarea,[contenteditable=true]')){"
             "const r=c.getBoundingClientRect();if(r.width>0&&r.height>0){el=c;break;}}}"
             "if(!el)return 'nofield';"
             "if(el.isContentEditable){el.textContent=v;}"
             "else{"
             "const proto=el.tagName==='TEXTAREA'?HTMLTextAreaElement.prototype:HTMLInputElement.prototype;"
             "Object.getOwnPropertyDescriptor(proto,'value').set.call(el,v);"
             "if(%@&&el.type!=='password')el.type='password';"
             "el.dispatchEvent(new Event('input',{bubbles:true}));"
             "el.dispatchEvent(new Event('change',{bubbles:true}));"
             "}"
             "return 'ok';"
             "})()", encoded, password ? @"true" : @"false"];
        [state->webView evaluateJavaScript:script completionHandler:nil];
        NotifyUnity(state, "OnBrowserStatus", @"Sent to the page");
    };
    if ([NSThread isMainThread]) inject(); else dispatch_async(dispatch_get_main_queue(), inject);
}

extern "C" void CBWebViewBack(int handle) {
    void (^go)(void) = ^{ CBWebViewState *s = ViewFor(handle); if (s && s->webView.canGoBack) [s->webView goBack]; };
    if ([NSThread isMainThread]) go(); else dispatch_async(dispatch_get_main_queue(), go);
}
extern "C" void CBWebViewForward(int handle) {
    void (^go)(void) = ^{ CBWebViewState *s = ViewFor(handle); if (s && s->webView.canGoForward) [s->webView goForward]; };
    if ([NSThread isMainThread]) go(); else dispatch_async(dispatch_get_main_queue(), go);
}
extern "C" void CBWebViewReload(int handle) {
    void (^go)(void) = ^{ CBWebViewState *s = ViewFor(handle); if (s) [s->webView reload]; };
    if ([NSThread isMainThread]) go(); else dispatch_async(dispatch_get_main_queue(), go);
}

extern "C" void CBWebViewPointer(int handle, float x, float y, int phase) {
    void (^pointer)(void) = ^{
        CBWebViewState *state = ViewFor(handle);
        if (!state) return;
        // phase: 0 = press, 1 = drag while held, 2 = release. The pinch acts like a left mouse
        // button over the page. Both touch and mouse event sequences are dispatched because sites
        // listen to either; the touch target stays on the element the press began on, as real
        // touches do. A release that stayed within 8 px of the press also dispatches a click, which
        // is what most sites' handlers wait for. The events are untrusted, so they drive site
        // JavaScript but not native scrolling (use the scroll buttons for that).
        NSString *touchName = phase == 0 ? @"touchstart" : (phase == 1 ? @"touchmove" : @"touchend");
        NSString *mouseName = phase == 0 ? @"mousedown" : (phase == 1 ? @"mousemove" : @"mouseup");
        NSString *script = [NSString stringWithFormat:
            @"(()=>{"
             "const x=%0.1f,y=%0.1f;"
             "const el=document.elementFromPoint(x,y);"
             "if(!el)return;"
             "window.__cb=window.__cb||{};"
             "if(%@){window.__cb.t=el;window.__cb.p={x:x,y:y};}"
             "window.__cb.last=el;"
             "if(%@&&el&&((el.tagName==='INPUT')||(el.tagName==='TEXTAREA')||el.isContentEditable))"
             "window.webkit&&window.webkit.messageHandlers&&window.webkit.messageHandlers.cb"
             "&&window.webkit.messageHandlers.cb.postMessage('field');"
             "const t=window.__cb.t||el;"
             "try{"
             "const touch=new Touch({identifier:1,target:t,clientX:x,clientY:y,screenX:x,screenY:y,"
             "pageX:x+window.scrollX,pageY:y+window.scrollY,radiusX:2,radiusY:2,rotationAngle:0,force:1});"
             "t.dispatchEvent(new TouchEvent('%@',{bubbles:true,cancelable:true,"
             "touches:%@?[]:[touch],targetTouches:%@?[]:[touch],changedTouches:[touch]}));"
             "}catch(e){}"
             "try{"
             "t.dispatchEvent(new MouseEvent('%@',{bubbles:true,cancelable:true,view:window,"
             "clientX:x,clientY:y,screenX:x,screenY:y,button:0,buttons:%d}));"
             "}catch(e){}"
             "if(%@){"
             "try{"
             "if(window.__cb.p){"
             "const dx=x-window.__cb.p.x,dy=y-window.__cb.p.y;"
             "if(dx*dx+dy*dy<64)t.dispatchEvent(new MouseEvent('click',{bubbles:true,cancelable:true,"
             "view:window,clientX:x,clientY:y,screenX:x,screenY:y,button:0}));"
             "}"
             "}catch(e){}"
             "window.__cb.t=null;window.__cb.p=null;"
             "}"
             "})()",
            x, y, phase == 0 ? @"true" : @"false", phase == 0 ? @"true" : @"false", touchName, phase == 2 ? @"true" : @"false",
            phase == 2 ? @"true" : @"false", mouseName, phase == 2 ? 0 : 1,
            phase == 2 ? @"true" : @"false"];
        [state->webView evaluateJavaScript:script completionHandler:nil];
    };
    if ([NSThread isMainThread]) pointer(); else dispatch_async(dispatch_get_main_queue(), pointer);
}

extern "C" void CBWebViewScroll(int handle, float amount) {
    void (^scroll)(void) = ^{
        CBWebViewState *state = ViewFor(handle);
        if (!state) return;
        NSString *script = [NSString stringWithFormat:@"window.scrollBy({top:%0.1f,behavior:'smooth'})", amount];
        [state->webView evaluateJavaScript:script completionHandler:nil];
    };
    if ([NSThread isMainThread]) scroll(); else dispatch_async(dispatch_get_main_queue(), scroll);
}

// True when every sampled pixel is the same colour, which for a freshly loaded page means WebKit
// has not painted any content into the view yet (only the white background shows).
static bool SnapshotIsUniform(const std::vector<uint8_t> &rgba) {
    if (rgba.size() < 8) return true;
    const size_t pixels = rgba.size() / 4;
    const size_t step = pixels / 512 + 1;
    const uint8_t *base = rgba.data();
    for (size_t i = step; i < pixels; i += step) {
        const uint8_t *p = rgba.data() + i * 4;
        if (p[0] != base[0] || p[1] != base[1] || p[2] != base[2]) return false;
    }
    return true;
}

extern "C" void CBWebViewRequestSnapshot(int handle) {
    void (^snapshot)(void) = ^{
        CBWebViewState *state = ViewFor(handle);
        if (!state || !state->loaded || state->snapshotPending) return;
        state->snapshotPending = true;
        WKSnapshotConfiguration *config = [[WKSnapshotConfiguration alloc] init];
        config.rect = CGRectMake(0, 0, state->width, state->height);
        [state->webView takeSnapshotWithConfiguration:config completionHandler:^(UIImage *image, NSError *error) {
            CBWebViewState *current = ViewFor(handle);
            if (!current) return;
            current->snapshotPending = false;
            CGImageRef cg = image.CGImage;
            if (error || !cg) {
                NSString *message = error.localizedDescription ?: @"WebKit returned an empty page image";
                NotifyUnity(current, "OnBrowserStatus", [@"Page snapshot failed: " stringByAppendingString:message]);
                NSLog(@"[Browser] Snapshot failed: %@", message);
                return;
            }
            const size_t w = (size_t)current->width, h = (size_t)current->height;
            std::vector<uint8_t> buffer(w * h * 4);
            CGColorSpaceRef color = CGColorSpaceCreateDeviceRGB();
            CGContextRef context = CGBitmapContextCreate(buffer.data(), w, h, 8, w * 4, color,
                kCGImageAlphaPremultipliedLast | kCGBitmapByteOrder32Big);
            if (context) {
                CGContextSetFillColorWithColor(context, UIColor.whiteColor.CGColor);
                CGContextFillRect(context, CGRectMake(0, 0, w, h));
                CGContextTranslateCTM(context, 0, h);
                CGContextScaleCTM(context, 1, -1);
                CGContextDrawImage(context, CGRectMake(0, 0, w, h), cg);
                CGContextRelease(context);
                if (!SnapshotIsUniform(buffer) || current->snapshotAttempts >= 5) {
                    if (current->snapshotAttempts > 0)
                        NSLog(@"[Browser] Page painted after %d blank snapshots", current->snapshotAttempts);
                    current->snapshotAttempts = 0;
                    current->rgba.swap(buffer);
                    current->version++;
                    NotifyUnity(current, "OnBrowserStatus", @"Page visible");
                } else {
                    // The load finished before WebKit painted a frame; give it a moment and try again.
                    current->snapshotAttempts++;
                    NotifyUnity(current, "OnBrowserStatus", @"Waiting for the page to paint…");
                    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(0.4 * NSEC_PER_SEC)),
                                   dispatch_get_main_queue(), ^{ CBWebViewRequestSnapshot(handle); });
                }
            } else {
                NotifyUnity(current, "OnBrowserStatus", @"Could not create the page image buffer");
            }
            CGColorSpaceRelease(color);
        }];
    };
    if ([NSThread isMainThread]) snapshot(); else dispatch_async(dispatch_get_main_queue(), snapshot);
}

extern "C" int CBWebViewIsLoaded(int handle) {
    CBWebViewState *state = ViewFor(handle);
    return state && state->loaded ? 1 : 0;
}

extern "C" int CBWebViewSnapshotVersion(int handle) {
    CBWebViewState *state = ViewFor(handle);
    return state ? state->version : -1;
}

extern "C" const void *CBWebViewSnapshotBytes(int handle) {
    CBWebViewState *state = ViewFor(handle);
    return state && state->version > 0 ? state->rgba.data() : nullptr;
}
