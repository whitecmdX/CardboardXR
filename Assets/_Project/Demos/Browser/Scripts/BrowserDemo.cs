using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using CardboardXR.Hands;
using CardboardXR.Interaction;
using CardboardXR.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Networking;
using UnityEngine.UI;
using UnityEngine.Video;

namespace CardboardXR.Demos.Browser
{
    // Several movable browser windows in the room. The gaze dot is the cursor; a hand pinch is the
    // left mouse button over a page: press to click, hold and drag to drag, open to release. Each
    // window has three pinch buttons: the top one moves it, the left corners turn and resize it.
    // Pinching one takes the window: while the pinch is held the window follows the hand, and after
    // it opens the window keeps following the head, which never leaves the camera's view, until the
    // next pinch lets go. WebKit snapshots are updated at a gentle rate.
    public class BrowserDemo : Demo, IPinchHandler
    {
        const int k_MaxWindows = 4;
        const float k_WindowDistance = 1.5f;
        readonly List<BrowserWindow> m_Windows = new();
        CoreServices m_Core;
        RectTransform m_Home;
        TMP_Text m_Status;
        BrowserWindow m_PressingWindow;
        BrowserWindow m_MovingWindow;
        BrowserWindow m_ResizingWindow;
        BrowserWindow m_RotatingWindow;
        BrowserWindow m_SteerWindow;

        public override void OnDemoEnter(CoreServices core)
        {
            m_Core = core;
            core.Placer.ObjectPrefab = null;
            PinchRouter.Handler = this;
            BuildHome();
            AddWindow("https://www.youtube.com", 0.72f, 0f);
            Debug.Log("[Browser] Ready: pinch a page to click and drag; use the window's corner buttons to move, turn, or resize it");
        }

        public override void OnDemoExit(CoreServices core)
        {
            if (ReferenceEquals(PinchRouter.Handler, this))
                PinchRouter.Clear();
            foreach (var window in m_Windows)
                window.Dispose();
            m_Windows.Clear();
        }

        public bool TryBeginPinch(GameObject gazeTarget, PinchSource source)
        {
            // Any pinch while a window is being steered lets go of it, whatever it's over, so a
            // window can be dropped without its own pinch landing on another control by accident.
            if (m_SteerWindow != null)
            {
                m_SteerWindow.EndSteer();
                m_SteerWindow = null;
                SetStatus("Placed");
                return true;
            }

            var action = gazeTarget != null ? gazeTarget.GetComponentInParent<BrowserAction>() : null;
            if (action != null)
            {
                action.Invoke();
                return true;
            }

            if (source == PinchSource.Hand)
            {
                var handleWindow = gazeTarget != null ? gazeTarget.GetComponentInParent<BrowserWindow>() : null;
                if (handleWindow != null)
                {
                    if (gazeTarget.GetComponentInParent<BrowserMoveHandle>() != null)
                    {
                        m_MovingWindow = handleWindow;
                        handleWindow.BeginMove(m_Core.HandTracker.PinchPoint, m_Core.Head);
                        TakeSteer(handleWindow, BrowserWindow.SteerMode.Move, "Move: turn your head, pinch to let go");
                        return true;
                    }
                    if (gazeTarget.GetComponentInParent<BrowserResizeHandle>() != null)
                    {
                        m_ResizingWindow = handleWindow;
                        handleWindow.BeginResize(m_Core.HandTracker.PinchPoint);
                        TakeSteer(handleWindow, BrowserWindow.SteerMode.Resize, "Resize: step closer or back, pinch to let go");
                        return true;
                    }
                    if (gazeTarget.GetComponentInParent<BrowserRotateHandle>() != null)
                    {
                        m_RotatingWindow = handleWindow;
                        handleWindow.BeginRotate(m_Core.HandTracker.PinchPoint);
                        TakeSteer(handleWindow, BrowserWindow.SteerMode.Rotate, "Turn: turn your head to rotate, pinch to let go");
                        return true;
                    }
                }
            }

            var window = gazeTarget != null ? gazeTarget.GetComponentInParent<BrowserWindow>() : null;
            if (window != null && window.Surface != null &&
                (gazeTarget.transform == window.Surface || gazeTarget.transform.IsChildOf(window.Surface)))
            {
                if (source == PinchSource.Hand)
                {
                    // The pinch is the mouse button: hold it on the page, drag while held.
                    if (window.PressAt(m_Core.Gaze.transform))
                    {
                        m_PressingWindow = window;
                        return true;
                    }
                    return false;
                }
                window.TapAt(m_Core.Gaze.transform);
                return true;
            }

            return false;
        }

        void TakeSteer(BrowserWindow window, BrowserWindow.SteerMode mode, string message)
        {
            m_SteerWindow = window;
            window.BeginSteer(mode, m_Core.Head);
            SetStatus(message);
        }

        public void EndPinch()
        {
            // The drag ends when the pinch does, but the steering keeps following the head until
            // the next pinch lets go.
            m_PressingWindow?.Release();
            m_PressingWindow = null;
            m_MovingWindow?.EndMove();
            m_MovingWindow = null;
            m_ResizingWindow?.EndResize();
            m_ResizingWindow = null;
            m_RotatingWindow?.EndRotate();
            m_RotatingWindow = null;
        }

        void BuildHome()
        {
            m_Home = WorldUi.Panel("Browser Home", transform, new Vector2(500f, 150f), k_WindowDistance);
            M3.Text("Title", m_Home, "Spatial Browser", M3Theme.Type.TitleLarge, new Vector2(0f, 42f), new Vector2(430f, 36f));
            M3.Text("Instructions", m_Home, "The gaze dot is your cursor; pinch to click and drag on a page. Pinch a window's top button to move it, or its left corners to turn and resize it: steer with your head, then pinch again to let go.",
                M3Theme.Type.BodyMedium, new Vector2(0f, -2f), new Vector2(440f, 48f));
            m_Status = M3.Text("Status", m_Home, "One window open", M3Theme.Type.LabelLarge, new Vector2(-130f, -48f),
                new Vector2(230f, 28f), M3Theme.OnSurfaceVariant);
            M3.Button("Add window", m_Home, "New window", M3Button.Variant.Filled, new Vector2(145f, -48f),
                AddWindowFromHome, "add", 190f);
            WorldUi.PlaceInFront(m_Home, m_Core.Head, 1.25f, -12f, -38f);
        }

        void AddWindowFromHome()
        {
            var slot = m_Windows.Count;
            var x = slot % 2 == 0 ? -0.72f : 0.72f;
            var y = slot < 2 ? 0f : -0.55f;
            AddWindow("https://www.youtube.com", x, y);
        }

        void AddWindow(string url, float horizontalOffset, float verticalOffset)
        {
            if (m_Windows.Count >= k_MaxWindows)
            {
                SetStatus("Four windows is the limit");
                return;
            }

            var window = BrowserWindow.Create(transform, url, CloseWindow, SetStatus, k_WindowDistance);
            m_Windows.Add(window);
            var head = m_Core.Head;
            var horizontal = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            if (horizontal.sqrMagnitude < 0.01f)
                horizontal = Vector3.forward;
            window.transform.position = head.position + horizontal * k_WindowDistance + head.right * horizontalOffset +
                                        Vector3.up * (0.12f + verticalOffset);
            window.transform.rotation = Quaternion.LookRotation(window.transform.position - head.position, Vector3.up);
            SetStatus($"{m_Windows.Count} window{(m_Windows.Count == 1 ? "" : "s")} open");
        }

        void CloseWindow(BrowserWindow window)
        {
            if (window == null)
                return;
            m_Windows.Remove(window);
            window.Dispose();
            SetStatus(m_Windows.Count == 0 ? "No windows open" : $"{m_Windows.Count} window(s) open");
        }

        void SetStatus(string value)
        {
            if (m_Status != null)
                m_Status.text = value;
        }

        void Update()
        {
            for (var i = 0; i < m_Windows.Count; i++)
                m_Windows[i].Tick();

            var held = m_Core.HandRig.IsPinching && m_Core.HandTracker.IsTracking;
            if (!held && (m_PressingWindow != null || m_MovingWindow != null || m_ResizingWindow != null ||
                          m_RotatingWindow != null))
            {
                EndPinch();
                return;
            }
            if (m_PressingWindow != null)
                m_PressingWindow.DragTo(m_Core.Gaze.transform);
            else if (m_MovingWindow != null)
                m_MovingWindow.MoveTo(m_Core.HandTracker.PinchPoint);
            else if (m_ResizingWindow != null)
                m_ResizingWindow.Resize(m_Core.HandTracker.PinchPoint);
            else if (m_RotatingWindow != null)
                m_RotatingWindow.Rotate(m_Core.HandTracker.PinchPoint);
            else if (m_SteerWindow != null)
                m_SteerWindow.Steer(m_Core.Gaze.transform, m_Core.Head);
        }
    }

    // These controls use the same gaze/pinch route as the rest of the app without depending on a
    // Unity EventSystem's Selectable handling. The native iOS page itself remains a non-interactive
    // snapshot surface; all actions are routed back through BrowserDemo.
    sealed class BrowserAction : MonoBehaviour, IPointerClickHandler
    {
        System.Action m_Action;

        public void Initialize(System.Action action) => m_Action = action;
        public void Invoke() => m_Action?.Invoke();
        public void OnPointerClick(PointerEventData eventData) => Invoke();
    }

    // Pinch targets on the window frame: the top one moves the window, the left corners turn and
    // resize it. All three are dragged the same way: pinch, hold, and move the hand.
    sealed class BrowserMoveHandle : MonoBehaviour { }
    sealed class BrowserResizeHandle : MonoBehaviour { }
    sealed class BrowserRotateHandle : MonoBehaviour { }

    sealed class BrowserWindow : MonoBehaviour
    {
        const float k_Width = 620f;
        const float k_Height = 500f;
        const int k_VideoWidth = 1280;
        const int k_VideoHeight = 720;

        // Public Piped instances that resolve a YouTube video into a stream URL WebKit's snapshot
        // pipeline can't provide (it captures every part of a page except video, WebKit bug 280824).
        static readonly string[] k_PipedApis =
        {
            "https://pipedapi.kavin.rocks",
            "https://pipedapi.adminforge.de",
            "https://api.piped.private.coffee",
            "https://pipedapi.reallyaweso.me",
            "https://pipedapi.drgns.space",
        };

        static readonly string[] k_InvidiousApis =
        {
            "https://inv.nadeko.net",
            "https://yewtu.be",
            "https://invidious.nerdvpn.de",
        };

        CardboardXRWebView m_Web;
        static int s_NextWindowId;
        TMP_Text m_Address;
        TMP_Text m_WindowStatus;
        RawImage m_Page;
        RectTransform m_Root;
        Vector3 m_BaseCanvasScale;
        float m_SizeScale = 1f;
        float m_ResizeStartDistance;
        float m_ResizeStartScale;
        Vector3 m_MoveStartPoint;
        Vector3 m_MoveStartPosition;
        Vector3 m_MoveRight;
        Vector3 m_MoveUp;
        Vector2 m_LastPointer;
        bool m_Pressing;
        VideoPlayer m_Video;
        RenderTexture m_VideoTexture;
        bool m_VideoMode;
        string m_CurrentVideoUrl;
        float m_VideoStart;
        List<string> m_PendingStreams;
        int m_StreamIndex;
        Coroutine m_Resolve;
        System.Action<BrowserWindow> m_Close;
        System.Action<string> m_Status;
        bool m_Disposed;

        public Transform Surface => m_Page != null ? m_Page.transform : null;

        public static BrowserWindow Create(Transform parent, string url, System.Action<BrowserWindow> close,
            System.Action<string> status, float distance)
        {
            var root = new GameObject("Browser Window", typeof(RectTransform));
            root.name = $"Browser Window {++s_NextWindowId}";
            root.transform.SetParent(parent, false);
            var window = root.AddComponent<BrowserWindow>();
            window.Build(url, close, status, distance);
            return window;
        }

        void Build(string url, System.Action<BrowserWindow> close, System.Action<string> status, float distance)
        {
            m_Close = close;
            m_Status = status;
            m_Root = M3.Canvas("Browser Panel", transform, new Vector2(k_Width, k_Height), distance,
                M3Theme.SurfaceContainer, M3Theme.k_ShapePanel);
            m_Root.gameObject.AddComponent<GazeCanvas>();
            m_BaseCanvasScale = m_Root.localScale;

            ActionButton("Back", m_Root, "arrow_back", new Vector2(-276f, 188f), () => m_Web.Back());
            ActionButton("Forward", m_Root, "arrow_forward", new Vector2(-222f, 188f), () => m_Web.Forward());
            ActionButton("Reload", m_Root, "refresh", new Vector2(-168f, 188f), () => m_Web.Reload());
            BuildAddressBar(url);
            ActionButton("Close", m_Root, "close", new Vector2(276f, 188f), () => m_Close?.Invoke(this));

            var pageObject = new GameObject("Page", typeof(RectTransform));
            var pageRect = (RectTransform)pageObject.transform;
            pageRect.SetParent(m_Root, false);
            pageRect.anchoredPosition = new Vector2(0f, -22f);
            pageRect.sizeDelta = new Vector2(590f, 326f);
            m_Page = pageRect.gameObject.AddComponent<RawImage>();
            m_Page.color = Color.white;
            m_Page.raycastTarget = true;
            // The native side fills the texture top-down, so the image reads upright as is.
            m_Page.uvRect = new Rect(0f, 0f, 1f, 1f);
            m_Page.texture = PlaceholderTexture();
            ActionButton("Scroll up", m_Root, "keyboard_arrow_up", new Vector2(-240f, -224f), () => Scroll(-380f), 48f);
            m_WindowStatus = M3.Text("Window status", m_Root, "", M3Theme.Type.LabelLarge, new Vector2(0f, 151f),
                new Vector2(560f, 20f), M3Theme.OnSurfaceVariant);
            M3.Text("Hint", m_Root, "Pinch page: click and drag · pinch a button to move, turn, resize", M3Theme.Type.LabelLarge,
                new Vector2(-10f, -224f), new Vector2(400f, 26f), M3Theme.OnSurfaceVariant);
            ActionButton("Scroll down", m_Root, "keyboard_arrow_down", new Vector2(222f, -224f), () => Scroll(380f), 48f);

            // Pinch buttons on the frame, like the rotate corner: top moves the window, the left
            // corners turn and resize it.
            PinchHandle("Move handle", new Vector2(0f, 234f), "open_with", typeof(BrowserMoveHandle));
            PinchHandle("Rotate handle", new Vector2(-299f, 232f), "360", typeof(BrowserRotateHandle));
            PinchHandle("Resize handle", new Vector2(-299f, -230f), "aspect_ratio", typeof(BrowserResizeHandle));
            ActionButton("Keyboard", m_Root, "edit", new Vector2(297f, -228f), () => m_Web?.PromptText(), 48f);

            StartWeb(url);
        }

        void PinchHandle(string name, Vector2 position, string icon, System.Type handleType)
        {
            var surface = M3.Surface(name, m_Root, position, new Vector2(48f, 48f),
                M3Theme.SurfaceContainerHighest, M3Theme.k_ShapeFull, raycastTarget: true);
            surface.gameObject.AddComponent(handleType);
            M3.Icon($"{name} icon", m_Root, icon, 24f, position, M3Theme.OnSurface);
        }

        void BuildAddressBar(string url)
        {
            var addressSurface = M3.Surface("Address field", m_Root, new Vector2(22f, 188f), new Vector2(272f, 44f),
                M3Theme.Surface, M3Theme.k_ShapeSmall, raycastTarget: true);
            addressSurface.gameObject.AddComponent<BrowserAction>().Initialize(OpenAddressPrompt);
            m_Address = M3.Text("Address", m_Root, url, M3Theme.Type.BodyMedium, new Vector2(4f, 188f),
                new Vector2(220f, 40f), M3Theme.OnSurface, TextAlignmentOptions.Left);
            ActionButton("Edit address", m_Root, "edit", new Vector2(184f, 188f), OpenAddressPrompt);
        }

        static void ActionButton(string name, RectTransform parent, string icon, Vector2 position, System.Action action, float size = 52f)
        {
            var background = M3.Surface(name, parent, position, new Vector2(size, size), M3Theme.SurfaceContainerHighest,
                M3Theme.k_ShapeFull, raycastTarget: true);
            background.gameObject.AddComponent<BrowserAction>().Initialize(action);
            M3.Icon($"{name} icon", parent, icon, size * 0.45f, position, M3Theme.OnSurface);
        }

        Texture2D PlaceholderTexture()
        {
            var texture = new Texture2D(CardboardXRWebView.Width, CardboardXRWebView.Height, TextureFormat.RGBA32, false);
            var pixels = new Color32[CardboardXRWebView.Width * CardboardXRWebView.Height];
            for (var i = 0; i < pixels.Length; i++) pixels[i] = new Color32(26, 31, 43, 255);
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            return texture;
        }

        void StartWeb(string url)
        {
            var placeholder = m_Page.texture;
            m_Web = new CardboardXRWebView(url, gameObject.name);
            m_Page.texture = m_Web.Texture;
            if (placeholder != null)
                Destroy(placeholder);
#if UNITY_IOS && !UNITY_EDITOR
            if (!m_Web.IsAvailable)
                SetStatus("WebKit could not start this browser window");
#else
            SetStatus("Live web pages require an iPhone build");
#endif
        }

        void SetStatus(string value)
        {
            // Every window reports its own state where the user can see it, not just on the home
            // panel: a black video or a slow page has to say what it is doing.
            if (m_WindowStatus != null)
                m_WindowStatus.text = value;
            m_Status?.Invoke(value);
        }

        public void Tick()
        {
            if (m_Web == null)
                return;
            if (m_VideoMode)
            {
                // A stream that neither renders nor errors within fifteen seconds is dead; fall
                // through to the next one instead of staring at a black window.
                if (m_Video != null && m_Video.frame < 0 && Time.unscaledTime - m_VideoStart > 15f)
                    TryNextStream();
                return;
            }
            m_Web.Tick();
            if (m_Address != null && !string.IsNullOrEmpty(m_Web.Url) && m_Address.text != m_Web.Url)
                m_Address.text = m_Web.Url;
        }

        public void Scroll(float amount)
        {
            // In video mode the scroll buttons seek ten seconds at a time.
            if (m_VideoMode && m_Video != null && m_Video.canSetTime)
            {
                m_Video.time = System.Math.Clamp(m_Video.time + System.Math.Sign(amount) * 10.0, 0.0, m_Video.length);
                return;
            }
            m_Web?.Scroll(amount);
        }

        // Where the gaze ray meets the page, in page points, y down from the top-left.
        bool PagePoint(Transform gaze, out Vector2 point)
        {
            point = Vector2.zero;
            var rect = m_Page.rectTransform;
            var ray = new Ray(gaze.position, gaze.forward);
            var plane = new Plane(rect.forward, rect.position);
            if (!plane.Raycast(ray, out var distance))
                return false;
            var local = rect.InverseTransformPoint(ray.GetPoint(distance));
            var bounds = rect.rect;
            if (!bounds.Contains(local))
                return false;
            point = new Vector2((local.x - bounds.xMin) / bounds.width * CardboardXRWebView.Width,
                                (1f - (local.y - bounds.yMin) / bounds.height) * CardboardXRWebView.Height);
            return true;
        }

        // The pinch as a left mouse button: press, drag while held, release when the fingers open.
        public bool PressAt(Transform gaze)
        {
            if (m_VideoMode)
            {
                ToggleVideo();
                return true;
            }
            if (m_Web == null || !PagePoint(gaze, out var point))
                return false;
            m_Pressing = true;
            m_LastPointer = point;
            m_Web.Pointer(point.x, point.y, 0);
            return true;
        }

        public void DragTo(Transform gaze)
        {
            if (!m_Pressing || !PagePoint(gaze, out var point) || (point - m_LastPointer).sqrMagnitude < 1f)
                return;
            m_LastPointer = point;
            m_Web.Pointer(point.x, point.y, 1);
        }

        public void Release()
        {
            if (!m_Pressing)
                return;
            m_Pressing = false;
            m_Web.Pointer(m_LastPointer.x, m_LastPointer.y, 2);
        }

        public void TapAt(Transform gaze)
        {
            if (m_VideoMode)
            {
                ToggleVideo();
                return;
            }
            if (m_Web == null || !PagePoint(gaze, out var point))
                return;
            m_Web.Pointer(point.x, point.y, 0);
            m_Web.Pointer(point.x, point.y, 2);
            SetStatus("Tapped the page");
        }

        void ToggleVideo()
        {
            if (m_Video == null)
                return;
            if (m_Video.isPlaying)
            {
                m_Video.Pause();
                SetStatus("Video paused — pinch to resume");
            }
            else
            {
                m_Video.Play();
                SetStatus("Playing video — pinch to pause");
            }
        }

        void OpenAddressPrompt()
        {
            if (m_Web == null)
                return;
            m_Web.PromptAddress();
            SetStatus("Enter a website address with the phone keyboard");
        }

        // The page says a text box was tapped: bring up the native keyboard right away, since web
        // text fields can't be focused from the synthetic taps iOS lets us send.
        public void OnFieldTapped() => m_Web?.PromptText();

        public void OnAddressSubmitted(string url)
        {
            if (m_Web == null || string.IsNullOrWhiteSpace(url))
                return;
            m_Web.Load(url);
            m_Address.text = m_Web.Url;
            SetStatus("Loading page…");
        }

        public void OnBrowserUrlChanged(string url)
        {
            if (m_Web == null || string.IsNullOrWhiteSpace(url))
                return;
            m_Web.SetCurrentUrl(url);
            if (m_Address != null)
                m_Address.text = m_Web.Url;
            MaybeOpenVideo(url);
        }

        // A YouTube watch page (navigated to or typed in) or a direct media file plays in the window
        // as real video; everything else shows the WebKit snapshot as usual.
        void MaybeOpenVideo(string url)
        {
            var id = YouTubeVideoId(url);
            var direct = id == null && IsDirectMedia(url);
            if (id == null && !direct)
            {
                m_CurrentVideoUrl = null;
                m_PendingStreams = null;
                m_StreamIndex = 0;
                if (m_VideoMode || m_Resolve != null)
                    ExitVideoMode();
                return;
            }
            if (m_VideoMode && m_CurrentVideoUrl == url)
                return;
            if (m_Resolve != null)
            {
                StopCoroutine(m_Resolve);
                m_Resolve = null;
            }
            m_CurrentVideoUrl = url;
            if (direct)
            {
                m_PendingStreams = null;
                m_StreamIndex = 0;
                PlayVideo(url.Trim(), url);
            }
            else
            {
                // Resolve inside the page first (its requests look like the browser's own, which
                // CDNs don't block); the plain HTTP resolver only runs if that fails.
                SetStatus("Finding the video stream…");
                m_Web.ResolveVideo(id);
            }
        }

        // The page's fetch() found playable stream URLs.
        public void OnVideoResolved(string urls)
        {
            if (m_CurrentVideoUrl == null || string.IsNullOrWhiteSpace(urls))
                return;
            var list = new List<string>();
            foreach (var u in urls.Split('\n'))
                if (!string.IsNullOrWhiteSpace(u))
                    list.Add(u.Trim());
            if (list.Count == 0)
            {
                OnVideoFailed();
                return;
            }
            m_PendingStreams = list;
            m_StreamIndex = 0;
            PlayVideo(list[0], m_CurrentVideoUrl);
        }

        // The page's fetch() came up empty; fall back to Unity's own HTTP resolver.
        public void OnVideoFailed()
        {
            if (m_CurrentVideoUrl == null)
                return;
            var id = YouTubeVideoId(m_CurrentVideoUrl);
            if (id != null)
                m_Resolve = StartCoroutine(ResolveYouTube(id, m_CurrentVideoUrl));
        }

        IEnumerator ResolveYouTube(string id, string pageUrl)
        {
            SetStatus("Finding the video stream…");

            // Ask every instance at once; whichever answers first with something usable wins.
            var requests = new List<UnityWebRequest>();
            foreach (var api in k_PipedApis)
            {
                var request = UnityWebRequest.Get($"{api}/streams/{id}");
                request.timeout = 10;
                requests.Add(request);
                request.SendWebRequest();
            }
            for (var i = 0; i < requests.Count; i++)
                while (!requests[i].isDone)
                    yield return null;

            // Muxed streams (video with sound) first, best quality on top: they play on iOS more
            // reliably than HLS playlists, which become the fallback.
            var muxed = new List<(string url, int quality)>();
            var playlists = new List<string>();
            foreach (var request in requests)
            {
                if (request.result == UnityWebRequest.Result.Success &&
                    JsonUtility.FromJson<PipedStreams>(request.downloadHandler.text) is { } streams)
                {
                    foreach (var stream in streams.videoStreams)
                    {
                        if (stream == null || stream.videoOnly || string.IsNullOrEmpty(stream.url))
                            continue;
                        var digits = new System.Text.StringBuilder();
                        foreach (var c in stream.quality ?? "")
                        {
                            if (char.IsDigit(c)) digits.Append(c);
                            else break;
                        }
                        if (int.TryParse(digits.ToString(), out var quality))
                            muxed.Add((stream.url, quality));
                    }
                    if (!string.IsNullOrEmpty(streams.hls))
                        playlists.Add(streams.hls);
                }
                request.Dispose();
            }
            requests.Clear();

            // Piped all down? Try Invidious mirrors, which serve the same muxed streams proxied
            // through the instance when asked with local=true.
            if (muxed.Count == 0 && playlists.Count == 0)
            {
                SetStatus("Trying mirror sources…");
                foreach (var api in k_InvidiousApis)
                {
                    using var request = UnityWebRequest.Get($"{api}/api/v1/videos/{id}?local=true");
                    request.timeout = 10;
                    yield return request.SendWebRequest();
                    if (request.result != UnityWebRequest.Result.Success)
                        continue;
                    var streams = JsonUtility.FromJson<InvidiousStreams>(request.downloadHandler.text);
                    if (streams == null)
                        continue;
                    foreach (var stream in streams.formatStreams)
                    {
                        if (stream == null || string.IsNullOrEmpty(stream.url))
                            continue;
                        var digits = new System.Text.StringBuilder();
                        foreach (var c in stream.quality ?? "")
                        {
                            if (char.IsDigit(c)) digits.Append(c);
                            else break;
                        }
                        if (int.TryParse(digits.ToString(), out var quality))
                            muxed.Add((stream.url, quality));
                    }
                    if (muxed.Count > 0)
                        break;
                }
            }

            m_PendingStreams = new List<string>();
            foreach (var (url, _) in muxed.OrderByDescending(m => m.quality))
                m_PendingStreams.Add(url);
            m_PendingStreams.AddRange(playlists);

            m_Resolve = null;
            Debug.Log($"[Browser] Resolved {m_PendingStreams.Count} stream(s) for video {id}");
            if (m_PendingStreams.Count == 0)
            {
                SetStatus("Could not find a stream for this video");
                yield break;
            }
            m_StreamIndex = 0;
            PlayVideo(m_PendingStreams[0], pageUrl);
        }

        void TryNextStream()
        {
            if (m_PendingStreams == null || m_StreamIndex >= m_PendingStreams.Count - 1)
            {
                ExitVideoMode();
                SetStatus("Could not play this video — try another one");
                return;
            }
            m_StreamIndex++;
            PlayVideo(m_PendingStreams[m_StreamIndex], m_CurrentVideoUrl);
        }

        void PlayVideo(string url, string pageUrl)
        {
            ExitVideoMode();
            m_VideoTexture = new RenderTexture(k_VideoWidth, k_VideoHeight, 0, RenderTextureFormat.ARGB32);
            m_Video = gameObject.AddComponent<VideoPlayer>();
            m_Video.playOnAwake = false;
            m_Video.source = VideoSource.Url;
            m_Video.url = url;
            m_Video.renderMode = VideoRenderMode.RenderTexture;
            m_Video.targetTexture = m_VideoTexture;
            m_Video.audioOutputMode = VideoAudioOutputMode.Direct;
            m_Video.aspectRatio = VideoAspectRatio.FitInside;
            m_Video.skipOnDrop = true;
            m_Video.errorReceived += OnVideoError;
            m_VideoMode = true;
            m_VideoStart = Time.unscaledTime;
            m_Page.texture = m_VideoTexture;
            m_Video.Play();
            Debug.Log($"[Browser] Playing video stream ({m_StreamIndex + 1}/{m_PendingStreams?.Count ?? 1}): {url}");
            SetStatus("Playing video — pinch it to pause, Back returns to the page");
        }

        void OnVideoError(VideoPlayer player, string message)
        {
            if (!m_VideoMode)
                return;
            Debug.Log($"[Browser] Video stream failed: {message}; trying the next one");
            // One mirror failing shouldn't end the watch: fall through to the next stream.
            TryNextStream();
        }

        public void ExitVideoMode()
        {
            if (m_Video != null)
            {
                m_Video.errorReceived -= OnVideoError;
                m_Video.Stop();
                Destroy(m_Video);
                m_Video = null;
            }
            if (m_VideoTexture != null)
            {
                m_VideoTexture.Release();
                Destroy(m_VideoTexture);
                m_VideoTexture = null;
            }
            if (m_VideoMode)
            {
                m_VideoMode = false;
                if (m_Web != null && m_Page != null)
                    m_Page.texture = m_Web.Texture;
            }
        }

        [Serializable]
        class PipedStreams
        {
            public string hls;
            public List<PipedStream> videoStreams = new();
        }

        [Serializable]
        class InvidiousStreams
        {
            public List<PipedStream> formatStreams = new();
        }

        [Serializable]
        class PipedStream
        {
            public string url;
            public string quality;
            public bool videoOnly;
        }

        static string YouTubeVideoId(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
                return null;
            var host = uri.Host.ToLowerInvariant();
            if (host.StartsWith("www."))
                host = host[4..];
            if (host == "youtu.be")
                return uri.AbsolutePath.Length > 1 ? uri.AbsolutePath.TrimStart('/') : null;
            if (host != "youtube.com" && host != "m.youtube.com" && host != "music.youtube.com")
                return null;
            var path = uri.AbsolutePath;
            if (path.StartsWith("/shorts/") || path.StartsWith("/embed/") || path.StartsWith("/live/"))
            {
                var parts = path.Split('/');
                return parts.Length > 2 && parts[2].Length > 0 ? parts[2] : null;
            }
            if (path != "/watch")
                return null;
            foreach (var pair in uri.Query.TrimStart('?').Split('&'))
            {
                var key = pair.Split('=');
                if (key.Length == 2 && key[0] == "v" && key[1].Length > 0)
                    return key[1];
            }
            return null;
        }

        static bool IsDirectMedia(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return false;
            Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri);
            var path = uri?.AbsolutePath ?? url.Trim();
            return path.EndsWith(".mp4") || path.EndsWith(".m3u8") || path.EndsWith(".mov") ||
                   path.EndsWith(".webm") || path.EndsWith(".mkv");
        }

        public void OnBrowserStatus(string status) => SetStatus(status);

        public void BeginMove(Vector3 handPoint, Transform camera)
        {
            m_MoveStartPoint = handPoint;
            m_MoveStartPosition = transform.position;
            // The window follows the hand one to one, in the screen plane.
            m_MoveRight = camera.right;
            m_MoveUp = camera.up;
        }

        public void MoveTo(Vector3 handPoint)
        {
            var delta = handPoint - m_MoveStartPoint;
            transform.position = m_MoveStartPosition + m_MoveRight * Vector3.Dot(delta, m_MoveRight) +
                                 m_MoveUp * Vector3.Dot(delta, m_MoveUp);
        }

        public void EndMove() { }

        public void BeginResize(Vector3 handPoint)
        {
            m_ResizeStartDistance = Mathf.Max(0.1f, Vector3.Distance(handPoint, transform.position));
            m_ResizeStartScale = m_SizeScale;
        }

        public void Resize(Vector3 handPoint)
        {
            var distance = Vector3.Distance(handPoint, transform.position);
            m_SizeScale = Mathf.Clamp(m_ResizeStartScale * distance / m_ResizeStartDistance, 0.05f, 10f);
            m_Root.localScale = m_BaseCanvasScale * m_SizeScale;
        }

        public void EndResize() { }

        public enum SteerMode { None, Move, Rotate, Resize }

        SteerMode m_Mode;
        float m_SteerDistance;
        float m_SteerPrevDistance;
        float m_SteerPrevHeadYaw;

        // While steered, the window follows the head — which is always tracked, unlike the hand.
        public void BeginSteer(SteerMode mode, Transform head)
        {
            m_Mode = mode;
            m_SteerDistance = Vector3.Distance(head.position, transform.position);
            m_SteerPrevDistance = m_SteerDistance;
            m_SteerPrevHeadYaw = YawOf(head.forward);
        }

        public void Steer(Transform gaze, Transform head)
        {
            var blend = 1f - Mathf.Exp(-Time.unscaledDeltaTime / 0.12f);
            switch (m_Mode)
            {
                case SteerMode.Move:
                {
                    var target = gaze.position + gaze.forward * m_SteerDistance;
                    transform.position = Vector3.Lerp(transform.position, target, blend);
                    break;
                }
                case SteerMode.Rotate:
                {
                    // Turn the window by the head's own yaw change, like turning a dial with your
                    // neck: nothing moves until you turn, so taking the window never flips it.
                    var yaw = YawOf(head.forward);
                    var delta = Mathf.Repeat(yaw - m_SteerPrevHeadYaw + 180f, 360f) - 180f;
                    m_SteerPrevHeadYaw = yaw;
                    delta = Mathf.Clamp(delta, -10f, 10f);
                    if (!Mathf.Approximately(delta, 0f))
                        transform.Rotate(0f, delta, 0f, Space.World);
                    break;
                }
                case SteerMode.Resize:
                {
                    // Step closer and the window grows; step back and it shrinks.
                    var distance = Vector3.Distance(head.position, transform.position);
                    if (distance > 0.05f && m_SteerPrevDistance > 0.05f)
                    {
                        m_SizeScale = Mathf.Clamp(m_SizeScale * (m_SteerPrevDistance / distance), 0.05f, 10f);
                        m_Root.localScale = m_BaseCanvasScale * m_SizeScale;
                    }
                    m_SteerPrevDistance = distance;
                    break;
                }
            }
        }

        public void EndSteer() => m_Mode = SteerMode.None;

        static float YawOf(Vector3 direction)
        {
            var flat = Vector3.ProjectOnPlane(direction, Vector3.up);
            return flat.sqrMagnitude < 1e-6f ? 0f : Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg;
        }

        public void BeginRotate(Vector3 handPoint)
        {
            m_LastFingerAngle = FingerAngle(handPoint);
        }

        public void Rotate(Vector3 handPoint)
        {
            // The pinched corner chases the finger's angle around the window's centre, so dragging
            // the finger left or right yaws the window; it stays upright, turning around world up.
            var angle = FingerAngle(handPoint);
            var delta = Mathf.Repeat(angle - m_LastFingerAngle + 180f, 360f) - 180f;
            m_LastFingerAngle = angle;
            delta = Mathf.Clamp(delta, -8f, 8f);
            if (Mathf.Abs(delta) < 0.01f)
                return;
            transform.Rotate(0f, delta, 0f, Space.World);
        }

        public void EndRotate() { }

        float m_LastFingerAngle;

        float FingerAngle(Vector3 handPoint)
        {
            var offset = handPoint - transform.position;
            offset.y = 0f;
            // A pinch point straight above or below the centre has no angle; keep the last one.
            return offset.sqrMagnitude < 0.000025f ? m_LastFingerAngle : Mathf.Atan2(offset.x, offset.z) * Mathf.Rad2Deg;
        }

        public void Dispose()
        {
            if (m_Disposed)
                return;
            m_Disposed = true;
            m_PendingStreams = null;
            ExitVideoMode();
            m_Web?.Dispose();
            m_Web = null;
            if (gameObject != null)
                Destroy(gameObject);
        }
    }
}
