#import <Foundation/Foundation.h>
#import <UIKit/UIKit.h>
#import <WebKit/WebKit.h>
#include <unordered_map>
#include <vector>

extern "C" UIView *UnityGetGLView();

struct CBWebViewState {
    __strong WKWebView *webView;
    int width;
    int height;
    int version;
    bool snapshotPending;
    std::vector<uint8_t> rgba;
};

static std::unordered_map<int, CBWebViewState *> s_Views;
static int s_NextHandle = 1;

static CBWebViewState *ViewFor(int handle) {
    auto found = s_Views.find(handle);
    return found == s_Views.end() ? nullptr : found->second;
}

extern "C" int CBWebViewCreate(int width, int height, const char *url) {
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
        webView.scrollView.contentInsetAdjustmentBehavior = UIScrollViewContentInsetAdjustmentNever;
        webView.scrollView.bounces = NO;
        webView.allowsBackForwardNavigationGestures = NO;
        UIView *unity = UnityGetGLView();
        [unity addSubview:webView];
        CBWebViewState *state = new CBWebViewState{webView, width, height, 0, false,
                                                    std::vector<uint8_t>((size_t)width * height * 4, 0)};
        handle = s_NextHandle++;
        s_Views[handle] = state;
        NSString *value = url ? [NSString stringWithUTF8String:url] : @"https://www.youtube.com";
        [webView loadRequest:[NSURLRequest requestWithURL:[NSURL URLWithString:value]]];
    };
    if ([NSThread isMainThread]) create(); else dispatch_sync(dispatch_get_main_queue(), create);
    return handle;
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
        if (!state || state->snapshotPending) return;
        state->snapshotPending = true;
        WKSnapshotConfiguration *config = [[WKSnapshotConfiguration alloc] init];
        config.rect = CGRectMake(0, 0, state->width, state->height);
        [state->webView takeSnapshotWithConfiguration:config completionHandler:^(UIImage *image, NSError *error) {
            CBWebViewState *current = ViewFor(handle);
            if (!current) return;
            current->snapshotPending = false;
            CGImageRef cg = image.CGImage;
            if (error || !cg) return;
            const size_t w = (size_t)current->width, h = (size_t)current->height;
            std::vector<uint8_t> buffer(w * h * 4);
            CGColorSpaceRef color = CGColorSpaceCreateDeviceRGB();
            CGContextRef context = CGBitmapContextCreate(buffer.data(), w, h, 8, w * 4, color,
                kCGImageAlphaPremultipliedLast | kCGBitmapByteOrder32Big);
            if (context) {
                CGContextTranslateCTM(context, 0, h);
                CGContextScaleCTM(context, 1, -1);
                CGContextDrawImage(context, CGRectMake(0, 0, w, h), cg);
                CGContextRelease(context);
                current->rgba.swap(buffer);
                current->version++;
            }
            CGColorSpaceRelease(color);
        }];
    };
    if ([NSThread isMainThread]) snapshot(); else dispatch_async(dispatch_get_main_queue(), snapshot);
}

extern "C" int CBWebViewSnapshotVersion(int handle) {
    CBWebViewState *state = ViewFor(handle);
    return state ? state->version : -1;
}

extern "C" const void *CBWebViewSnapshotBytes(int handle) {
    CBWebViewState *state = ViewFor(handle);
    return state && state->version > 0 ? state->rgba.data() : nullptr;
}
