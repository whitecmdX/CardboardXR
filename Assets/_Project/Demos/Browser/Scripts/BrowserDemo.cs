using System.Collections.Generic;
using CardboardXR.Hands;
using CardboardXR.Interaction;
using CardboardXR.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace CardboardXR.Demos.Browser
{
    // Several movable browser windows in the room. Look at web content and pinch to follow links;
    // grab a panel by its top bar to place it elsewhere. WebKit snapshots are updated at a gentle rate.
    public class BrowserDemo : Demo, IPinchHandler
    {
        const int k_MaxWindows = 4;
        const float k_WindowDistance = 1.5f;
        readonly List<BrowserWindow> m_Windows = new();
        CoreServices m_Core;
        RectTransform m_Home;
        TMP_Text m_Status;
        BrowserWindow m_RotatingWindow;

        public override void OnDemoEnter(CoreServices core)
        {
            m_Core = core;
            core.Placer.ObjectPrefab = null;
            PinchRouter.Handler = this;
            BuildHome();
            AddWindow("https://www.youtube.com", 0.72f, 0f);
            Debug.Log("[Browser] Ready: grab a top bar to move a window; look at a page and pinch to open a link");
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
            var action = gazeTarget != null ? gazeTarget.GetComponentInParent<BrowserAction>() : null;
            if (action != null)
            {
                action.Invoke();
                return true;
            }

            var rotateHandle = gazeTarget != null ? gazeTarget.GetComponentInParent<BrowserRotateHandle>() : null;
            if (source == PinchSource.Hand && rotateHandle != null)
            {
                m_RotatingWindow = rotateHandle.GetComponentInParent<BrowserWindow>();
                if (m_RotatingWindow != null)
                {
                    m_RotatingWindow.BeginRotate(m_Core.HandTracker.PinchPoint);
                    return true;
                }
            }

            if (source == PinchSource.Hand && m_Core.HandRig.HasGrabTarget)
                return false;

            var window = gazeTarget != null ? gazeTarget.GetComponentInParent<BrowserWindow>() : null;
            if (window != null && window.Surface != null &&
                (gazeTarget.transform == window.Surface || gazeTarget.transform.IsChildOf(window.Surface)))
            {
                window.TapAt(m_Core.Gaze.transform);
                return true;
            }

            return false;
        }

        public void EndPinch()
        {
            m_RotatingWindow?.EndRotate();
            m_RotatingWindow = null;
        }

        void BuildHome()
        {
            m_Home = WorldUi.Panel("Browser Home", transform, new Vector2(500f, 150f), k_WindowDistance);
            M3.Text("Title", m_Home, "Spatial Browser", M3Theme.Type.TitleLarge, new Vector2(0f, 42f), new Vector2(430f, 36f));
            M3.Text("Instructions", m_Home, "Grab a top bar to move a window; pinch its top-left corner and drag to turn it; look at a page and pinch to follow a link.",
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

            if (m_RotatingWindow == null)
                return;
            if (!m_Core.HandRig.IsPinching || !m_Core.HandTracker.IsTracking)
                EndPinch();
            else
                m_RotatingWindow.Rotate(m_Core.HandTracker.PinchPoint);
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

    sealed class BrowserRotateHandle : MonoBehaviour { }

    sealed class BrowserWindow : MonoBehaviour
    {
        const float k_Width = 620f;
        const float k_Height = 500f;
        CardboardXRWebView m_Web;
        static int s_NextWindowId;
        TMP_Text m_Address;
        RawImage m_Page;
        RectTransform m_Root;
        BoxCollider m_GrabCollider;
        float m_LastFingerAngle;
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
            m_Page.uvRect = new Rect(0f, 1f, 1f, -1f);
            m_Page.texture = PlaceholderTexture();
            ActionButton("Scroll up", m_Root, "keyboard_arrow_up", new Vector2(-275f, -224f), () => m_Web.Scroll(-380f), 48f);
            M3.Text("Hint", m_Root, "Pinch links · drag top bar to move · pinch top-left corner to turn", M3Theme.Type.LabelLarge,
                new Vector2(-5f, -224f), new Vector2(380f, 26f), M3Theme.OnSurfaceVariant);
            ActionButton("Scroll down", m_Root, "keyboard_arrow_down", new Vector2(222f, -224f), () => m_Web.Scroll(380f), 48f);

            // A pinch target in the panel's top-left corner: pinch it and the window yaws to follow
            // the finger, so a window moved overhead can be turned to face you again.
            var rotate = M3.Surface("Rotate handle", m_Root, new Vector2(-297f, 230f), new Vector2(40f, 40f),
                M3Theme.SurfaceContainerHighest, M3Theme.k_ShapeFull, raycastTarget: true);
            rotate.gameObject.AddComponent<BrowserRotateHandle>();
            M3.Icon("Rotate icon", m_Root, "360", 20f, new Vector2(-297f, 230f), M3Theme.OnSurface);

            var body = gameObject.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            m_GrabCollider = gameObject.AddComponent<BoxCollider>();
            var metersPerDp = m_Root.GetComponent<M3Canvas>().Meters(1f);
            // Keep the physical grab zone behind the UI plane so it cannot intercept gaze clicks.
            m_GrabCollider.center = new Vector3(0f, 188f * metersPerDp, 0.04f);
            m_GrabCollider.size = new Vector3(k_Width * metersPerDp, M3.k_ButtonHeight * metersPerDp, 0.04f);
            var grab = gameObject.AddComponent<XRGrabInteractable>();
            grab.movementType = XRGrabInteractable.MovementType.Instantaneous;
            grab.trackPosition = true;
            grab.trackRotation = false;
            grab.throwOnDetach = false;
            StartWeb(url);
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
                m_Status?.Invoke("WebKit could not start this browser window");
#else
            m_Status?.Invoke("Live web pages require an iPhone build");
#endif
        }

        public void Tick()
        {
            if (m_Web == null)
                return;
            m_Web.Tick();
            if (m_Address != null && !string.IsNullOrEmpty(m_Web.Url) && m_Address.text != m_Web.Url)
                m_Address.text = m_Web.Url;
        }

        public void TapAt(Transform gaze)
        {
            if (m_Web == null || gaze == null)
                return;
            var rect = m_Page.rectTransform;
            var ray = new Ray(gaze.position, gaze.forward);
            var plane = new Plane(rect.forward, rect.position);
            if (!plane.Raycast(ray, out var distance))
                return;
            var local = rect.InverseTransformPoint(ray.GetPoint(distance));
            var bounds = rect.rect;
            if (!bounds.Contains(local))
                return;
            var u = (local.x - bounds.xMin) / bounds.width;
            var v = (local.y - bounds.yMin) / bounds.height;
            m_Web.Tap(u, v);
            m_Status?.Invoke("Link opened");
        }

        void OpenAddressPrompt()
        {
            if (m_Web == null)
                return;
            m_Web.PromptAddress();
            m_Status?.Invoke("Enter a website address with the phone keyboard");
        }

        public void OnAddressSubmitted(string url)
        {
            if (m_Web == null || string.IsNullOrWhiteSpace(url))
                return;
            m_Web.Load(url);
            m_Address.text = m_Web.Url;
            m_Status?.Invoke("Loading page…");
        }

        public void OnBrowserUrlChanged(string url)
        {
            if (m_Web == null || string.IsNullOrWhiteSpace(url))
                return;
            m_Web.SetCurrentUrl(url);
            if (m_Address != null)
                m_Address.text = m_Web.Url;
        }

        public void OnBrowserStatus(string status) => m_Status?.Invoke(status);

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
            m_Web?.Dispose();
            m_Web = null;
            if (gameObject != null)
                Destroy(gameObject);
        }
    }
}
