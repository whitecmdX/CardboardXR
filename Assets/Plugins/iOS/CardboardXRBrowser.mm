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
    __strong NSString *unityObjectName;
    int width;
    int height;
    int version;
    bool snapshotPending;
    bool loaded;
    std::vector<uint8_t> rgba;

    CBWebViewState(WKWebView *view, int w, int h)
        : webView(view), navigationDelegate(nil), unityObjectName(nil), width(w), height(h), version(0),
          snapshotPending(false), loaded(false), rgba((size_t)w * h * 4, 0) {}
};

static std::unordered_map<int, CBWebViewState *> s_Views;
static int s_NextHandle = 1;

extern "C" void CBWebViewRequestSnapshot(int handle);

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

@interface CBWebViewNavigationDelegate : NSObject <WKNavigationDelegate>
@property(nonatomic, assign) int handle;
- (void)report:(NSError *)error;
@end

@implementation CBWebViewNavigationDelegate
- (void)webView:(WKWebView *)webView didStartProvisionalNavigation:(WKNavigation *)navigation {
    CBWebViewState *state = ViewFor(self.handle);
    if (state) {
        state->loaded = false;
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
        WKWebViewConfiguration *configuration = [[WKWebViewConfiguration alloc] init];
        configuration.allowsInlineMediaPlayback = YES;
        if (@available(iOS 10.0, *))
            configuration.mediaTypesRequiringUserActionForPlayback = WKAudiovisualMediaTypeNone;
        WKWebView *webView = [[WKWebView alloc] initWithFrame:CGRectMake(0, 0, width, height)
                                                configuration:configuration];
        webView.opaque = YES;
        webView.alpha = 0.001;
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
        [unity addSubview:webView];
        CBWebViewState *state = new CBWebViewState(webView, width, height);
        state->unityObjectName = unityObjectName ? [NSString stringWithUTF8String:unityObjectName] : @"";
        handle = s_NextHandle++;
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

extern "C" void CBWebViewTap(int handle, float x, float y) {
    void (^tap)(void) = ^{
        CBWebViewState *state = ViewFor(handle);
        if (!state) return;
        NSString *script = [NSString stringWithFormat:
            @"(()=>{const e=document.elementFromPoint(%0.1f,%0.1f);if(!e)return;const a=e.closest('a');if(a){location.href=a.href;return;}e.click();})()", x, y];
        [state->webView evaluateJavaScript:script completionHandler:nil];
    };
    if ([NSThread isMainThread]) tap(); else dispatch_async(dispatch_get_main_queue(), tap);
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

extern "C" void CBWebViewRequestSnapshot(int handle) {
    void (^snapshot)(void) = ^{
        CBWebViewState *state = ViewFor(handle);
        if (!state || !state->loaded || state->snapshotPending) return;
        state->snapshotPending = true;
        WKSnapshotConfiguration *config = [[WKSnapshotConfiguration alloc] init];
        config.rect = CGRectMake(0, 0, state->width, state->height);
        config.afterScreenUpdates = YES;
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
                current->rgba.swap(buffer);
                current->version++;
                NotifyUnity(current, "OnBrowserStatus", @"Page visible");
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
