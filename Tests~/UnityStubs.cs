#pragma warning disable CS0660, CS0661
using System;
using System.Collections.Generic;

namespace UnityEngine {
    [AttributeUsage(AttributeTargets.All)] public class SerializeFieldAttribute : Attribute { }
    public enum RuntimeInitializeLoadType { BeforeSceneLoad, AfterSceneLoad }
    [AttributeUsage(AttributeTargets.Method)]
    public class RuntimeInitializeOnLoadMethodAttribute : Attribute {
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType t) { }
    }

    public struct Vector3 {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 zero => new Vector3(0, 0, 0);
        public static Vector3 right => new Vector3(1, 0, 0);
        public static Vector3 left => new Vector3(-1, 0, 0);
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator *(Vector3 a, float d) => new Vector3(a.x * d, a.y * d, a.z * d);
        public static Vector3 LerpUnclamped(Vector3 a, Vector3 b, float t) =>
            new Vector3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);
    }

    public struct Color {
        public float r, g, b, a;
        public Color(float r, float g, float b, float a = 1f) { this.r = r; this.g = g; this.b = b; this.a = a; }
        public static Color white => new Color(1, 1, 1, 1);
        public static Color red => new Color(1, 0, 0, 1);
        public static Color LerpUnclamped(Color x, Color y, float t) =>
            new Color(x.r + (y.r - x.r) * t, x.g + (y.g - x.g) * t, x.b + (y.b - x.b) * t, x.a + (y.a - x.a) * t);
    }

    public static class Mathf {
        public static float Sqrt(float f) => (float)Math.Sqrt(f);
        public static float LerpUnclamped(float a, float b, float t) => a + (b - a) * t;
    }

    public class Object {
        internal bool destroyed;
        public static bool operator ==(Object a, Object b) {
            bool an = ReferenceEquals(a, null) || a.destroyed;
            bool bn = ReferenceEquals(b, null) || b.destroyed;
            if (an || bn) return an && bn;
            return ReferenceEquals(a, b);
        }
        public static bool operator !=(Object a, Object b) => !(a == b);
        public override bool Equals(object o) => ReferenceEquals(this, o);
        public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
        public static readonly List<Object> pendingDestroy = new List<Object>();
        public static void Destroy(Object o) { pendingDestroy.Add(o); }
        public static void FlushDestroy() {
            foreach (Object o in pendingDestroy) {
                o.destroyed = true;
                if (o is GameObject g) foreach (Component c in g.comps) c.destroyed = true;
            }
            pendingDestroy.Clear();
        }
        public static void DontDestroyOnLoad(Object o) { }
    }

    [AttributeUsage(AttributeTargets.All)] public class HeaderAttribute : Attribute { public HeaderAttribute(string s) { } }
    public struct Vector2 {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
        public static implicit operator Vector2(Vector3 v) => new Vector2(v.x, v.y);
    }
    public struct Rect {
        public float x, y, width, height;
        public Rect(float x, float y, float w, float h) { this.x = x; this.y = y; width = w; height = h; }
        public bool Contains(Vector2 p) => p.x >= x && p.x <= x + width && p.y >= y && p.y <= y + height;
    }
    public enum RenderMode { ScreenSpaceOverlay, ScreenSpaceCamera, WorldSpace }
    public class Camera : Component { }
    public class Canvas : Component { public RenderMode renderMode; public Camera worldCamera; }
    public class Sprite : Object { public string name; }
    public class Shader {
        static readonly Dictionary<string, int> ids = new Dictionary<string, int>();
        public static int PropertyToID(string n) { if (!ids.TryGetValue(n, out int i)) ids[n] = i = ids.Count + 100; return i; }
    }
    public class Material : Object {
        public readonly Dictionary<int, float> floats = new Dictionary<int, float>();
        public Color color;
        public void SetFloat(int id, float v) => floats[id] = v;
        public float GetFloat(string n) => floats[Shader.PropertyToID(n)];
    }

    public class Component : Object {
        public GameObject gameObject;
        public Transform transform => gameObject.transform;
        public T GetComponent<T>() where T : class { foreach (Component c in gameObject.comps) if (c is T t) return t; return null; }
    }
    public class Behaviour : Component { public bool enabled = true; }
    public class MonoBehaviour : Behaviour { }
    public class Transform : Component { public Vector3 position; public Vector3 localPosition; public Vector3 eulerAngles; }
    public class RectTransform : Transform { public Rect screenRect; }
    public static class RectTransformUtility {
        public static bool RectangleContainsScreenPoint(RectTransform rt, Vector2 p, Camera cam) => rt.screenRect.Contains(p);
    }
    public class Renderer : Component { Material mat = new Material(); public Material material => mat; }

    public class GameObject : Object {
        internal readonly List<Component> comps = new List<Component>();
        public Transform transform;
        public bool activeSelf = true;
        public static int ActiveQueries;
        public bool activeInHierarchy { get { ActiveQueries++; return activeSelf && !destroyed; } }
        public GameObject() { transform = new Transform { gameObject = this }; comps.Add(transform); }
        public void SetActive(bool b) { activeSelf = b; }
        public T AddComponent<T>() where T : Component, new() { T c = new T { gameObject = this }; comps.Add(c); return c; }
        public T GetComponent<T>() where T : class { foreach (Component c in comps) if (c is T t) return t; return null; }
        public void GetComponentsInChildren<T>(bool includeInactive, List<T> result) {
            result.Clear();
            foreach (Component c in comps) if (c is T t) result.Add(t);
        }
    }

    public static class Time { public static float deltaTime; }
    public static class Input {
        public static bool mouse0, mouse1;
        public static Vector3 mousePosition;
        public static bool GetMouseButtonDown(int b) => b == 0 ? mouse0 : mouse1;
    }
    public static class Application { public static event Action quitting; }
    public static class Debug {
        public static readonly List<string> warnings = new List<string>();
        public static readonly List<string> errors = new List<string>();
        public static void Log(string s) { }
        public static void LogWarning(string s) { warnings.Add(s); }
        public static void LogError(string s) { errors.Add(s); }
    }
}

namespace UnityEngine.UI {
    public class Graphic : UnityEngine.Component {
        public UnityEngine.Color color = UnityEngine.Color.white;
        public UnityEngine.RectTransform rectTransform => GetComponent<UnityEngine.RectTransform>();
        readonly UnityEngine.Canvas cv = new UnityEngine.Canvas();
        public UnityEngine.Canvas canvas => cv;
    }
    public class Image : Graphic { public UnityEngine.Sprite sprite; }
}

namespace UnityEngine.SceneManagement {
    public enum LoadSceneMode { Single, Additive }
    public struct Scene {
        public static readonly List<GameObject> roots = new List<GameObject>();
        public GameObject[] GetRootGameObjects() => roots.ToArray();
    }
    public static class SceneManager {
        public static event Action<Scene, LoadSceneMode> sceneLoaded;
        public static readonly List<string> loaded = new List<string>();
        public static void LoadScene(string name) { loaded.Add(name); }
        public static void RaiseLoaded() => sceneLoaded?.Invoke(new Scene(), LoadSceneMode.Single);
    }
}

namespace UnityEngine.PlayerLoop { public struct Update { } }

namespace UnityEngine.LowLevel {
    public struct PlayerLoopSystem {
        public delegate void UpdateFunction();
        public Type type;
        public PlayerLoopSystem[] subSystemList;
        public UpdateFunction updateDelegate;
    }
    public static class PlayerLoop {
        static PlayerLoopSystem current;
        public static PlayerLoopSystem GetDefaultPlayerLoop() => new PlayerLoopSystem {
            subSystemList = new[] { new PlayerLoopSystem { type = typeof(UnityEngine.PlayerLoop.Update), subSystemList = new PlayerLoopSystem[0] } }
        };
        public static void SetPlayerLoop(PlayerLoopSystem s) { current = s; }
        /// <summary>テスト用: Update サブシステム内の delegate を全部実行</summary>
        public static void RunUpdate() {
            foreach (var s in current.subSystemList)
                if (s.type == typeof(UnityEngine.PlayerLoop.Update))
                    foreach (var sub in s.subSystemList) sub.updateDelegate?.Invoke();
        }
    }
}
