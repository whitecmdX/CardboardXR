using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace CardboardXR.Demos.Browser
{
    // Small iOS WKWebView bridge. Web content is snapshotted into a Unity texture so each page can be
    // a real, movable world-space surface. WebKit remains platform-native; other platforms show a hint.
    sealed class CardboardXRWebView : IDisposable
    {
        public const int Width = 960;
        public const int Height = 540;

#if UNITY_IOS && !UNITY_EDITOR
        [DllImport("__Internal")] static extern int CBWebViewCreate(int width, int height, string url, string unityObjectName);
        [DllImport("__Internal")] static extern void CBWebViewDestroy(int handle);
        [DllImport("__Internal")] static extern void CBWebViewLoad(int handle, string url);
        [DllImport("__Internal")] static extern void CBWebViewPromptAddress(int handle, string currentUrl);
        [DllImport("__Internal")] static extern void CBWebViewBack(int handle);
        [DllImport("__Internal")] static extern void CBWebViewForward(int handle);
        [DllImport("__Internal")] static extern void CBWebViewReload(int handle);
        [DllImport("__Internal")] static extern void CBWebViewPointer(int handle, float x, float y, int phase);
        [DllImport("__Internal")] static extern void CBWebViewPromptText(int handle);
        [DllImport("__Internal")] static extern void CBWebViewResolveVideo(int handle, string videoId);
        [DllImport("__Internal")] static extern void CBWebViewScroll(int handle, float amount);
        [DllImport("__Internal")] static extern void CBWebViewRequestSnapshot(int handle);
        [DllImport("__Internal")] static extern int CBWebViewSnapshotVersion(int handle);
        [DllImport("__Internal")] static extern IntPtr CBWebViewSnapshotBytes(int handle);
        [DllImport("__Internal")] static extern int CBWebViewIsLoaded(int handle);
#endif

        int m_Handle;
        int m_Version = -1;
        float m_NextSnapshot;
        public Texture2D Texture { get; }
        public bool IsAvailable => m_Handle != 0;
        public string Url { get; private set; }
        public event Action Changed;

        public CardboardXRWebView(string initialUrl, string unityObjectName)
        {
            Url = NormalizeUrl(initialUrl);
            Texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false, false)
            {
                name = "Browser page",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
#if UNITY_IOS && !UNITY_EDITOR
            m_Handle = CBWebViewCreate(Width, Height, Url, unityObjectName);
#endif
        }

        public void Load(string url)
        {
            Url = NormalizeUrl(url);
#if UNITY_IOS && !UNITY_EDITOR
            if (m_Handle != 0)
                CBWebViewLoad(m_Handle, Url);
#endif
        }

        public void PromptAddress()
        {
#if UNITY_IOS && !UNITY_EDITOR
            if (m_Handle != 0)
                CBWebViewPromptAddress(m_Handle, Url);
#endif
        }

        // Opens the native text dialog that injects what you type into the page box you last tapped.
        public void PromptText()
        {
#if UNITY_IOS && !UNITY_EDITOR
            if (m_Handle != 0)
                CBWebViewPromptText(m_Handle);
#endif
        }

        // Asks the page itself to resolve a YouTube video into stream URLs; the results arrive as
        // OnVideoResolved / OnVideoFailed on the BrowserWindow.
        public void ResolveVideo(string videoId)
        {
#if UNITY_IOS && !UNITY_EDITOR
            if (m_Handle != 0)
                CBWebViewResolveVideo(m_Handle, videoId);
#endif
        }

        public void SetCurrentUrl(string url) => Url = NormalizeUrl(url);

        public void Back()
        {
#if UNITY_IOS && !UNITY_EDITOR
            if (m_Handle != 0) CBWebViewBack(m_Handle);
#endif
        }

        public void Forward()
        {
#if UNITY_IOS && !UNITY_EDITOR
            if (m_Handle != 0) CBWebViewForward(m_Handle);
#endif
        }

        public void Reload()
        {
#if UNITY_IOS && !UNITY_EDITOR
            if (m_Handle != 0) CBWebViewReload(m_Handle);
#endif
        }

        // phase: 0 = press, 1 = drag while held, 2 = release. Coordinates are page points, y down
        // from the top-left corner of the page.
        public void Pointer(float x, float y, int phase)
        {
#if UNITY_IOS && !UNITY_EDITOR
            if (m_Handle != 0) CBWebViewPointer(m_Handle, x, y, phase);
#endif
        }

        public void Scroll(float amount)
        {
#if UNITY_IOS && !UNITY_EDITOR
            if (m_Handle != 0) CBWebViewScroll(m_Handle, amount);
#endif
        }

        public void Tick()
        {
#if UNITY_IOS && !UNITY_EDITOR
            if (m_Handle == 0 || Time.unscaledTime < m_NextSnapshot || CBWebViewIsLoaded(m_Handle) == 0)
                return;
            m_NextSnapshot = Time.unscaledTime + 0.35f;
            var version = CBWebViewSnapshotVersion(m_Handle);
            if (version <= 0 || version == m_Version)
            {
                CBWebViewRequestSnapshot(m_Handle);
                return;
            }
            var pixels = CBWebViewSnapshotBytes(m_Handle);
            if (pixels == IntPtr.Zero)
                return;
            Texture.LoadRawTextureData(pixels, Width * Height * 4);
            Texture.Apply(false, false);
            m_Version = version;
            Changed?.Invoke();
#endif
        }

        public void Dispose()
        {
#if UNITY_IOS && !UNITY_EDITOR
            if (m_Handle != 0)
            {
                CBWebViewDestroy(m_Handle);
                m_Handle = 0;
            }
#endif
            if (Texture != null)
                UnityEngine.Object.Destroy(Texture);
        }

        static string NormalizeUrl(string value)
        {
            var input = string.IsNullOrWhiteSpace(value) ? "https://www.youtube.com" : value.Trim();
            if (input.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                return input;

            // Treat a phrase or a single word as a search; add HTTPS to host-like input.
            if (input.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) >= 0 || !input.Contains("."))
                return "https://www.google.com/search?q=" + Uri.EscapeDataString(input);
            return "https://" + input;
        }
    }
}
