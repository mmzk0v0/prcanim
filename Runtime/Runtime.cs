using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using ULPLSystem = UnityEngine.LowLevel.PlayerLoopSystem;
using ULPLoop = UnityEngine.LowLevel.PlayerLoop;

// ============================================================================
//  PRCAnim DSL  (Unity 2021.2+ / C# 9)
//
//  進行ルール
//    Do(ops...)        起動したら即、次へ (完了を待たない)
//    Wait(ops...)      全 op が完了するまで待つ
//    Wait(float)       時間待ち
//    Wait(cond)        条件が true になるまで待つ (Func<bool> / state付き / PRCBool)
//    Do(timeline)      子 Timeline を別トラックで起動 (Wait(timeline) なら完了待ち)
//    Tag(name)         位置ラベル。Jump の飛び先
//    Hold()            このトラックをここで止める。Jump されるまで動かない
//    Watch(cond, tag)  cond が false→true になった瞬間に、このトラックを tag へ Jump する (エッジ駆動)。
//                      Timeline 全体に効く宣言で、書く位置は関係ない。同時に成立したら先に書いた方が勝ち
//    Unwatch()         ここから先、このトラックの Watch をやめる (やめると Hold 中は休眠に戻る)
//    Call(action)      その場で処理を呼んで次へ (シーン遷移など DSL にない処理用)。Call(state, static x => ...) なら GC なし
//    Break()           囲んでいる Splash ブロックを抜けて親の続きへ (Splash 外なら 1 周の終わりへ)
//    Splash(timeline)  子の中身(とタグ)を、その場で親に展開する (ビルド時のスナップショット)
//
//  実行ルール
//    * 同じ (対象, プロパティ) に新しい op が来たら、古い op はキャンセルされる (完了扱い)
//    * Jump は即時ではなく、次の PlayerLoop(Update 末尾) で処理される
//      -> Update() 内で Jump → フラグ true, の順に書いても、フラグ Set(false) が後から効く
//    * Jump 時、そのトラックが Wait で待っていた op は打ち切り (現在値のまま)。Do で起動した op は継続
//    * 1 周で一度も待たない Repeat は、1 フレームに MaxStepsPerTick 回で打ち切って警告する
//    * 余った時間は次のステップへ持ち越す (Repeat してもズレない)
//    * 実行中のアロケーションは 0。デリゲートやクロージャ等は Create() (組み立て時) にだけ発生する
//
//  性能メモ
//    * 競合判定は (対象, プロパティ) をキーにした辞書で O(1)。op 開始のたびに全 Track を舐めない
//    * 完了済みの root / op を持たない Hold 中の Track は『休眠』扱いで、毎フレームの走査から外れる
//      (Jump されると復帰)。破棄の検出は 120 フレームごとの掃除で行う
//    * activeInHierarchy (ネイティブ呼び出し) は GameObject ごとに 1 フレーム 1 回まで
// ============================================================================
namespace PRCAnim {


    public enum Ease {
        Linear,
        EaseInOutCirc
    }

    public interface IPRCAnim {
        public Timeline Create();
    }

    public sealed class PRCBool {
        public bool Value;
        public PRCBool(bool initial = false) => Value = initial;
        public static implicit operator PRCBool(bool initial) => new PRCBool(initial);
        public static implicit operator bool(PRCBool h) => h.Value;
    }

    // ------------------------------------------------------------------------
    //  Timeline (定義側。実行状態は Track が持つ)
    // ------------------------------------------------------------------------
    public class Timeline {
        public GameObject objInstance;
        public IPRCAnim owner;
        public bool loop;

        internal readonly List<Step> steps = new List<Step>();
        internal readonly Dictionary<string, int> tags = new Dictionary<string, int>();
        internal readonly List<Watcher> watchers = new List<Watcher>();

        /// <summary>そのタグを持つ全トラックへ Jump する</summary>
        public static void Jump(string tag) => TimelineRunner.QueueJump(null, tag);

        /// <summary>owner が作成した Timeline のトラックだけに Jump する</summary>
        public static void Jump(IPRCAnim owner, string tag) => TimelineRunner.QueueJump(owner, tag);

        public Timeline() { }
        public Timeline(GameObject obj, IPRCAnim owner = null, bool loop = false) {
            objInstance = obj;
            this.owner = owner;
            this.loop = loop;
        }

        // ---- 進行 ----------------------------------------------------------
        public Timeline Do(params TimelineArg[] args) => AddOps(args, false);
        public Timeline Wait(params TimelineArg[] args) => AddOps(args, true);

        public Timeline Wait(float waitTime) {
            steps.Add(new Step { kind = StepKind.Delay, time = waitTime });
            return this;
        }

        public Timeline Wait(Func<bool> cond) {
            if (cond == null) { Debug.LogError("[PRCAnim] Wait(cond): cond is null."); return this; }
            steps.Add(new Step { kind = StepKind.Cond, cond = new FuncCond(cond) });
            return this;
        }

        /// <summary>state を引数で渡す版。static ラムダと組み合わせるとクロージャが作られない</summary>
        public Timeline Wait<T>(T state, Func<T, bool> cond) {
            if (cond == null) { Debug.LogError("[PRCAnim] Wait(state, cond): cond is null."); return this; }
            steps.Add(new Step { kind = StepKind.Cond, cond = new StateCond<T>(state, cond) });
            return this;
        }

        public Timeline Wait(PRCBool flag) {
            if (flag == null) { Debug.LogError("[PRCAnim] Wait(flag): flag is null."); return this; }
            steps.Add(new Step { kind = StepKind.Cond, cond = new FlagCond(flag) });
            return this;
        }

        public Timeline Call(Action action) {
            if (action == null) { Debug.LogError("[PRCAnim] Call: action is null."); return this; }
            steps.Add(new Step { kind = StepKind.Call, call = new ActionCall(action) });
            return this;
        }

        /// <summary>state を引数で渡す版。static ラムダと組み合わせるとクロージャが作られない</summary>
        public Timeline Call<T>(T state, Action<T> action) {
            if (action == null) { Debug.LogError("[PRCAnim] Call(state, action): action is null."); return this; }
            steps.Add(new Step { kind = StepKind.Call, call = new StateCall<T>(state, action) });
            return this;
        }

        // ---- 監視 ----------------------------------------------------------
        public Timeline Watch(Func<bool> cond, string tag) => AddWatcher(cond == null ? null : new FuncCond(cond), tag);

        /// <summary>state を引数で渡す版。static ラムダと組み合わせるとクロージャが作られない</summary>
        public Timeline Watch<T>(T state, Func<T, bool> cond, string tag) =>
            AddWatcher(cond == null ? null : new StateCond<T>(state, cond), tag);

        public Timeline Watch(PRCBool flag, string tag) => AddWatcher(flag == null ? null : new FlagCond(flag), tag);

        public Timeline Unwatch() {
            steps.Add(new Step { kind = StepKind.Unwatch });
            return this;
        }

        Timeline AddWatcher(ICond cond, string tag) {
            if (cond == null || string.IsNullOrEmpty(tag)) { Debug.LogError("[PRCAnim] Watch: cond or tag is empty."); return this; }
            watchers.Add(new Watcher { cond = cond, tag = tag });
            return this;
        }

        public Timeline Hold() {
            steps.Add(new Step { kind = StepKind.Hold });
            return this;
        }

        public Timeline Break() {
            steps.Add(new Step { kind = StepKind.Break, target = -1 });
            return this;
        }

        // ---- 構造 ----------------------------------------------------------
        public Timeline Tag(string name) {
            if (string.IsNullOrEmpty(name)) { Debug.LogError("[PRCAnim] Tag: name is empty."); return this; }
            AddTag(name, steps.Count);
            steps.Add(new Step { kind = StepKind.Tag });
            return this;
        }

        /// <summary>child の中身とタグを、ここに展開する。child の Break はこの位置の直後へ抜ける</summary>
        public Timeline Splash(Timeline child) {
            if (child == null || child == this) { Debug.LogError("[PRCAnim] Splash: invalid timeline."); return this; }
            if (child.loop) Debug.LogWarning("[PRCAnim] Splash: child.loop is ignored (it is inlined).");
            int start = steps.Count;
            int end = start + child.steps.Count;
            foreach (KeyValuePair<string, int> kv in child.tags) AddTag(kv.Key, start + kv.Value);
            watchers.AddRange(child.watchers);
            for (int i = 0; i < child.steps.Count; i++) {
                Step s = child.steps[i];
                if (s.kind == StepKind.Break) s.target = s.target < 0 ? end : s.target + start;
                steps.Add(s);
            }
            return this;
        }

        // ---- 内部 ----------------------------------------------------------
        void AddTag(string name, int index) {
            if (tags.ContainsKey(name)) {
                Debug.LogWarning("[PRCAnim] Duplicate tag '" + name + "' (first one is used).");
                return;
            }
            tags.Add(name, index);
        }

        Timeline AddOps(TimelineArg[] args, bool blocking) {
            bool hasEase = false, hasTime = false;
            Ease modEase = Ease.Linear;
            float modTime = 0f;
            if (args != null) {
                foreach (TimelineArg a in args) {
                    InputData d = a.inputData;
                    if (a.timeline != null || d == null) continue;
                    if (d.kind == InputKind.ModEase) { hasEase = true; modEase = d.easeType; } else if (d.kind == InputKind.ModTime) { hasTime = true; modTime = d.targetTime; }
                }
            }

            List<Op> ops = new List<Op>();
            if (args != null) {
                foreach (TimelineArg a in args) {
                    Op op = null;
                    if (a.timeline != null) {
                        if (a.timeline == this) { Debug.LogError("[PRCAnim] A timeline cannot start itself."); continue; }
                        if (blocking && a.timeline.loop)
                            Debug.LogWarning("[PRCAnim] Wait on a looping timeline never completes. Use Do().");
                        op = new ChildOp(a.timeline);
                    } else if (a.inputData != null) {
                        InputData d = a.inputData;
                        if (d.kind == InputKind.ModEase || d.kind == InputKind.ModTime) continue;
                        op = OpFactory.Create(d);
                        if (op == null) continue;
                        op.ease = d.hasEase ? d.easeType : (hasEase ? modEase : Ease.Linear);
                        op.duration = op.Instant ? 0f : (d.hasTime ? d.targetTime : (hasTime ? modTime : 0f));
                    }
                    if (op != null) { op.key = new OpKey(op.Target, op.Prop); ops.Add(op); }
                }
            }
            if (ops.Count == 0) Debug.LogWarning("[PRCAnim] " + (blocking ? "Wait" : "Do") + "() has no operation.");
            steps.Add(new Step { kind = StepKind.Ops, blocking = blocking, ops = ops.ToArray() });
            return this;
        }
    }

    // ------------------------------------------------------------------------
    //  Builder helpers
    // ------------------------------------------------------------------------
    public enum InputKind { None, MaterialFloat, ImageSprite, ImageAlpha, BoolSet, Pos, Rot, Col, ModEase, ModTime }

    public class InputData {
        public InputKind kind;

        public Material m;
        public string name;
        public float from;
        public float to;

        public Sprite s;
        public Image i;

        public PRCBool pb;
        public bool b;

        public Transform tf;
        public Vector3 vFrom, vTo;
        public bool hasFrom;
        public bool local; // Pos: localPosition で動かす

        public Graphic g;
        public Color cFrom, cTo;

        public Ease easeType;
        public bool hasEase;
        public float targetTime;
        public bool hasTime;

        public InputData(InputKind kind) { this.kind = kind; }
        public InputData(Material m, string name, float from, float to) {
            kind = InputKind.MaterialFloat;
            this.m = m; this.name = name; this.from = from; this.to = to;
        }
        public InputData(Ease easeType) {
            kind = InputKind.ModEase;
            this.easeType = easeType; hasEase = true;
        }
        public InputData(float targetTime) {
            kind = InputKind.ModTime;
            this.targetTime = targetTime; hasTime = true;
        }
        public InputData(Image i, Sprite s) {
            kind = InputKind.ImageSprite;
            this.i = i; this.s = s;
        }
        public InputData(PRCBool pb, bool b) {
            kind = InputKind.BoolSet;
            this.pb = pb; this.b = b;
        }
    }

    public struct TimelineArg {
        public InputData inputData;
        public Timeline timeline;
        public TimelineArg(InputData inputData) { this.inputData = inputData; timeline = null; }
        public TimelineArg(Timeline timeline) { inputData = null; this.timeline = timeline; }
        public static implicit operator TimelineArg(InputData inputData) => new TimelineArg(inputData);
        public static implicit operator TimelineArg(Timeline timeline) => new TimelineArg(timeline);
        public static implicit operator TimelineArg(Ease easeType) => new TimelineArg(new InputData(easeType));
        public static implicit operator TimelineArg(float targetTime) => new TimelineArg(new InputData(targetTime));
    }

    public static class TimelineExtensions {

        public static Timeline Fall(this IPRCAnim instance) => NewTimeline(instance, false);
        public static Timeline Repeat(this IPRCAnim instance) => NewTimeline(instance, true);

        static Timeline NewTimeline(IPRCAnim instance, bool loop) {
            GameObject obj = null;
            if (instance is Component comp && comp != null) obj = comp.gameObject;
            return new Timeline(obj, instance, loop);
        }

        // ---- 修飾 ----
        public static InputData Ease(this InputData data, Ease easeType) {
            data.easeType = easeType;
            data.hasEase = true;
            return data;
        }

        public static InputData Time(this InputData data, float targetTime) {
            data.targetTime = targetTime;
            data.hasTime = true;
            return data;
        }

        // ---- Material ----
        public static InputData Set(this Material m, string name, float from, float to) {
            return new InputData(m, name, from, to);
        }

        // ---- Image ----
        public static InputData Set(this Image i, Sprite s) {
            return new InputData(i, s);
        }

        /// <summary>Sprite を切り替えてから alpha を from→to</summary>
        public static InputData Set(this Image i, Sprite s, float from, float to) {
            return new InputData(InputKind.ImageAlpha) { i = i, s = s, from = from, to = to };
        }

        /// <summary>alpha を from→to</summary>
        public static InputData Set(this Image i, float from, float to) {
            return new InputData(InputKind.ImageAlpha) { i = i, from = from, to = to };
        }

        // ---- PRCBool ----
        public static InputData Set(this PRCBool pb, bool b) {
            return new InputData(pb, b);
        }

        // ---- GameObject: 位置 / 回転(オイラー角) / 色 。from 省略時は実行開始時の現在値 ----
        public static InputData Pos(this GameObject go, Vector3 to) {
            return new InputData(InputKind.Pos) { tf = go.transform, vTo = to };
        }
        public static InputData Pos(this GameObject go, Vector3 from, Vector3 to) {
            return new InputData(InputKind.Pos) { tf = go.transform, vFrom = from, vTo = to, hasFrom = true };
        }
        /// <summary>localPosition 版 (UI の「x -1920 → 0」のような親基準の移動はこちら)</summary>
        public static InputData LocalPos(this GameObject go, Vector3 to) {
            return new InputData(InputKind.Pos) { tf = go.transform, vTo = to, local = true };
        }
        public static InputData LocalPos(this GameObject go, Vector3 from, Vector3 to) {
            return new InputData(InputKind.Pos) { tf = go.transform, vFrom = from, vTo = to, hasFrom = true, local = true };
        }
        public static InputData Rot(this GameObject go, Vector3 toEuler) {
            return new InputData(InputKind.Rot) { tf = go.transform, vTo = toEuler };
        }
        public static InputData Rot(this GameObject go, Vector3 fromEuler, Vector3 toEuler) {
            return new InputData(InputKind.Rot) { tf = go.transform, vFrom = fromEuler, vTo = toEuler, hasFrom = true };
        }
        public static InputData Col(this GameObject go, Color to) {
            InputData d = ColBase(go);
            d.cTo = to;
            return d;
        }
        public static InputData Col(this GameObject go, Color from, Color to) {
            InputData d = ColBase(go);
            d.cFrom = from; d.cTo = to; d.hasFrom = true;
            return d;
        }
        /// <summary>Graphic (Image など) を直接指定する版。GetComponent の曖昧さがない</summary>
        public static InputData Col(this Graphic g, Color to) {
            return new InputData(InputKind.Col) { g = g, cTo = to };
        }
        public static InputData Col(this Graphic g, Color from, Color to) {
            return new InputData(InputKind.Col) { g = g, cFrom = from, cTo = to, hasFrom = true };
        }
        static InputData ColBase(GameObject go) {
            InputData d = new InputData(InputKind.Col);
            Graphic g = go.GetComponent<Graphic>();
            if (g != null) { d.g = g; return d; }
            Renderer r = go.GetComponent<Renderer>();
            if (r != null) d.m = r.material; // 初回だけインスタンス化される
            return d;
        }
    }

    // ========================================================================
    //  Internal: ops
    // ========================================================================

    /// <summary>競合判定のキー。target は参照同一性で比較する (Unity の == は使わない)</summary>
    internal readonly struct OpKey : IEquatable<OpKey> {
        public readonly object target;
        public readonly int prop;
        public OpKey(object target, int prop) { this.target = target; this.prop = prop; }
        public bool Equals(OpKey o) => ReferenceEquals(target, o.target) && prop == o.prop;
        public override bool Equals(object o) => o is OpKey k && Equals(k);
        public override int GetHashCode() =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(target) * 397 ^ prop;
    }

    internal sealed class ActiveOp {
        public Op op;
        public bool registered; // TimelineRunner の競合辞書に載っている
        public float elapsed;
        public bool blocking;
        public bool cancelled;
        // 開始時の値 (アロケーションを避けるため Op 側ではなくここに持つ)
        public Vector3 v0;
        public Color c0;
        // 子 Timeline
        public Track child;
        public int childVersion;
    }

    internal abstract class Op {
        public OpKey key; // ビルド時に 1 回だけ計算する (Target / Prop を毎回呼ばない)
        public Ease ease;
        public float duration;
        internal virtual bool Instant => false;
        /// <summary>競合判定用のキー (Target, Prop)。同じキーの新しい op が古い op をキャンセルする</summary>
        internal abstract object Target { get; }
        internal virtual int Prop => 0;
        internal virtual void Begin(ActiveOp a) { }
        internal abstract void Apply(ActiveOp a, float t);
    }

    internal static class OpFactory {
        // Prop の予約値 (Transform / Graphic 用)
        public const int PropColor = 1;
        public const int PropSprite = 2;
        public const int PropPos = 3;
        public const int PropRot = 4;

        public static Op Create(InputData d) {
            switch (d.kind) {
                case InputKind.MaterialFloat:
                    if (d.m == null || string.IsNullOrEmpty(d.name)) break;
                    return new MatFloatOp(d.m, d.name, d.from, d.to);
                case InputKind.ImageSprite:
                    if (d.i == null) break;
                    return new ImageSpriteOp(d.i, d.s);
                case InputKind.ImageAlpha:
                    if (d.i == null) break;
                    return new ImageAlphaOp(d.i, d.s, d.from, d.to);
                case InputKind.BoolSet:
                    if (d.pb == null) break;
                    return new BoolOp(d.pb, d.b);
                case InputKind.Pos:
                    if (d.tf == null) break;
                    return new PosOp(d.tf, d.local, d.hasFrom, d.vFrom, d.vTo);
                case InputKind.Rot:
                    if (d.tf == null) break;
                    return new RotOp(d.tf, d.hasFrom, d.vFrom, d.vTo);
                case InputKind.Col:
                    if (d.g == null && d.m == null) break;
                    return new ColOp(d.g, d.m, d.hasFrom, d.cFrom, d.cTo);
            }
            Debug.LogError("[PRCAnim] Operation skipped: target is missing (" + d.kind + ").");
            return null;
        }
    }

    internal sealed class MatFloatOp : Op {
        readonly Material m; readonly int id; readonly float from, to;
        public MatFloatOp(Material m, string name, float from, float to) {
            this.m = m; id = Shader.PropertyToID(name); this.from = from; this.to = to;
        }
        internal override object Target => m;
        internal override int Prop => id;
        internal override void Apply(ActiveOp a, float t) => m.SetFloat(id, Mathf.LerpUnclamped(from, to, t));
    }

    internal sealed class ImageSpriteOp : Op {
        readonly Image img; readonly Sprite sprite;
        public ImageSpriteOp(Image img, Sprite sprite) { this.img = img; this.sprite = sprite; }
        internal override bool Instant => true;
        internal override object Target => img;
        internal override int Prop => OpFactory.PropSprite;
        internal override void Apply(ActiveOp a, float t) => img.sprite = sprite;
    }

    internal sealed class ImageAlphaOp : Op {
        readonly Image img; readonly Sprite sprite; readonly float from, to;
        public ImageAlphaOp(Image img, Sprite sprite, float from, float to) {
            this.img = img; this.sprite = sprite; this.from = from; this.to = to;
        }
        internal override object Target => img;
        internal override int Prop => OpFactory.PropColor;
        internal override void Begin(ActiveOp a) { if (sprite != null) img.sprite = sprite; }
        internal override void Apply(ActiveOp a, float t) {
            Color c = img.color;
            c.a = Mathf.LerpUnclamped(from, to, t);
            img.color = c;
        }
    }

    internal sealed class BoolOp : Op {
        readonly PRCBool flag; readonly bool value;
        public BoolOp(PRCBool flag, bool value) { this.flag = flag; this.value = value; }
        internal override bool Instant => true;
        internal override object Target => flag;
        internal override void Apply(ActiveOp a, float t) => flag.Value = value;
    }

    internal sealed class PosOp : Op {
        readonly Transform tf; readonly bool local; readonly bool hasFrom; readonly Vector3 from, to;
        public PosOp(Transform tf, bool local, bool hasFrom, Vector3 from, Vector3 to) {
            this.tf = tf; this.local = local; this.hasFrom = hasFrom; this.from = from; this.to = to;
        }
        internal override object Target => tf;
        internal override int Prop => OpFactory.PropPos;
        internal override void Begin(ActiveOp a) => a.v0 = hasFrom ? from : (local ? tf.localPosition : tf.position);
        internal override void Apply(ActiveOp a, float t) {
            Vector3 v = Vector3.LerpUnclamped(a.v0, to, t);
            if (local) tf.localPosition = v; else tf.position = v;
        }
    }

    internal sealed class RotOp : Op {
        readonly Transform tf; readonly bool hasFrom; readonly Vector3 from, to;
        public RotOp(Transform tf, bool hasFrom, Vector3 from, Vector3 to) {
            this.tf = tf; this.hasFrom = hasFrom; this.from = from; this.to = to;
        }
        internal override object Target => tf;
        internal override int Prop => OpFactory.PropRot;
        internal override void Begin(ActiveOp a) => a.v0 = hasFrom ? from : tf.eulerAngles;
        internal override void Apply(ActiveOp a, float t) => tf.eulerAngles = Vector3.LerpUnclamped(a.v0, to, t);
    }

    internal sealed class ColOp : Op {
        readonly Graphic g; readonly Material m; readonly bool hasFrom; readonly Color from, to;
        public ColOp(Graphic g, Material m, bool hasFrom, Color from, Color to) {
            this.g = g; this.m = m; this.hasFrom = hasFrom; this.from = from; this.to = to;
        }
        internal override object Target => g != null ? (object)g : m;
        internal override int Prop => OpFactory.PropColor;
        internal override void Begin(ActiveOp a) => a.c0 = hasFrom ? from : (g != null ? g.color : m.color);
        internal override void Apply(ActiveOp a, float t) {
            Color c = Color.LerpUnclamped(a.c0, to, t);
            if (g != null) g.color = c; else m.color = c;
        }
    }

    /// <summary>子 Timeline の起動。完了判定は Track が行う</summary>
    internal sealed class ChildOp : Op {
        public readonly Timeline timeline;
        public ChildOp(Timeline timeline) { this.timeline = timeline; }
        internal override object Target => timeline;
        internal override void Apply(ActiveOp a, float t) { }
    }

    internal static class EaseFn {
        public static float Eval(Ease e, float t) {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            switch (e) {
                case Ease.EaseInOutCirc:
                    if (t < 0.5f) return (1f - Mathf.Sqrt(1f - 4f * t * t)) * 0.5f;
                    float u = -2f * t + 2f;
                    return (Mathf.Sqrt(1f - u * u) + 1f) * 0.5f;
                default:
                    return t;
            }
        }
    }

    // ========================================================================
    //  Internal: steps / conditions
    // ========================================================================

    internal enum StepKind { Delay, Ops, Cond, Tag, Hold, Break, Call, Unwatch }

    internal struct Watcher {
        public ICond cond;
        public string tag;
    }

    internal struct Step {
        public StepKind kind;
        public bool blocking;
        public float time;
        public Op[] ops;
        public ICond cond;
        public ICall call;
        public int target; // Break の飛び先。-1 = 未解決 (Splash の外 → 1 周の終わり)
    }

    internal interface ICond { bool Check(); }
    internal interface ICall { void Invoke(); }

    internal sealed class ActionCall : ICall {
        readonly Action a;
        public ActionCall(Action a) { this.a = a; }
        public void Invoke() => a();
    }

    internal sealed class StateCall<T> : ICall {
        readonly T state; readonly Action<T> a;
        public StateCall(T state, Action<T> a) { this.state = state; this.a = a; }
        public void Invoke() => a(state);
    }

    internal sealed class FuncCond : ICond {
        readonly Func<bool> f;
        public FuncCond(Func<bool> f) { this.f = f; }
        public bool Check() => f();
    }

    internal sealed class StateCond<T> : ICond {
        readonly T state; readonly Func<T, bool> f;
        public StateCond(T state, Func<T, bool> f) { this.state = state; this.f = f; }
        public bool Check() => f(state);
    }

    internal sealed class FlagCond : ICond {
        readonly PRCBool flag;
        public FlagCond(PRCBool flag) { this.flag = flag; }
        public bool Check() => flag.Value;
    }

    // ========================================================================
    //  Internal: Track (Timeline の実行インスタンス)
    // ========================================================================

    internal sealed class Track {
        enum State { Ready, WaitTime, WaitOps, WaitCond, Holding }

        const int MaxStepsPerTick = 512;

        public Timeline def;
        public bool isRoot;
        public bool dead;      // 完了/破棄済み。ランナーが回収する
        public bool finished;  // root が最後まで実行した状態 (Jump で復帰できる)
        public int version;    // プール再利用の検出用

        readonly List<ActiveOp> active = new List<ActiveOp>(8);
        bool begun;
        State state;
        int cursor;
        float timer, waitTarget, carry, waitLeftover;
        ICond cond;
        int blockingCount;
        bool warnedSpin;
        bool warnedTag;
        bool watching;      // Watch が有効
        bool[] watchPrev;   // 各 Watch の前回の値 (立ち上がり検出用)

        public void Init(Timeline d, bool root) {
            def = d; isRoot = root;
            dead = false; finished = false; begun = false;
            state = State.Ready; cursor = 0;
            timer = 0f; waitTarget = 0f; carry = 0f; waitLeftover = float.MaxValue;
            cond = null; blockingCount = 0; warnedSpin = false; warnedTag = false;
            int n = d.watchers.Count;
            watching = n > 0;
            if (watching) {
                if (watchPrev == null || watchPrev.Length < n) watchPrev = new bool[n];
                else Array.Clear(watchPrev, 0, n);
            }
        }

        public void Recycle() {
            version++;
            def = null; cond = null;
            active.Clear();
        }

        /// <summary>毎フレーム回す必要がない状態。終了済み / op を持たない Hold 中。Jump で復帰する</summary>
        public bool Dormant => !watching && (finished || (state == State.Holding && active.Count == 0));

        public void Kill() {
            if (dead) return;
            dead = true;
            TimelineRunner.MarkDirty();
            for (int i = 0; i < active.Count; i++) ReleaseActive(active[i]);
            active.Clear();
            blockingCount = 0;
        }

        public void JumpTo(int index) {
            if (dead) return;
            // Wait で待っていた op は打ち切り。Do で起動した op は継続する
            for (int i = active.Count - 1; i >= 0; i--) {
                ActiveOp a = active[i];
                if (!a.blocking) continue;
                active.RemoveAt(i);
                ReleaseActive(a);
            }
            blockingCount = 0;
            cursor = index;
            state = State.Ready;
            carry = 0f; timer = 0f; cond = null;
            finished = false; warnedSpin = false; begun = true;
        }

        public void Tick(float dt) {
            if (dead) return;
            if (!begun) { begun = true; RunSteps(); return; }
            if (watching) EvaluateWatchers();
            if (dead || finished) return;

            for (int i = 0; i < active.Count;) {
                ActiveOp a = active[i];
                bool done;
                float left = 0f;
                if (a.cancelled) {
                    done = true;
                } else if (a.child != null) {
                    // 子は同フレームで先に更新される (Runner が後ろから回す)。完了時の余り時間は 0 扱い
                    done = a.child.version != a.childVersion || a.child.dead;
                } else {
                    a.elapsed += dt;
                    done = Evaluate(a, out left);
                }
                if (!done) { i++; continue; }
                active.RemoveAt(i);
                if (a.blocking) {
                    blockingCount--;
                    if (left < waitLeftover) waitLeftover = left;
                }
                ReleaseActive(a);
            }
            if (state == State.WaitTime) timer += dt;
            RunSteps();
        }

        // ---- 内部 ----------------------------------------------------------

        /// <summary>false→true になった Watch のうち、先に書いたものへ Jump する。後ろのものの変化は無視される</summary>
        void EvaluateWatchers() {
            List<Watcher> ws = def.watchers;
            int fire = -1;
            for (int i = 0; i < ws.Count; i++) {
                bool now = ws[i].cond.Check();
                if (now && !watchPrev[i] && fire < 0) fire = i;
                watchPrev[i] = now;
            }
            if (fire < 0) return;
            if (def.tags.TryGetValue(ws[fire].tag, out int index)) JumpTo(index);
            else if (!warnedTag) {
                warnedTag = true;
                Debug.LogWarning("[PRCAnim] Watch: tag '" + ws[fire].tag + "' not found.");
            }
        }

        static bool Evaluate(ActiveOp a, out float left) {
            float d = a.op.duration;
            if (d <= 0f) {
                a.op.Apply(a, 1f);
                left = a.elapsed;
                return true;
            }
            float t = a.elapsed / d;
            if (t >= 1f) {
                a.op.Apply(a, 1f);
                left = a.elapsed - d;
                return true;
            }
            a.op.Apply(a, EaseFn.Eval(a.op.ease, t));
            left = 0f;
            return false;
        }

        static void ReleaseActive(ActiveOp a) {
            if (a.child != null && a.child.version == a.childVersion) a.child.Kill();
            TimelineRunner.ReleaseOp(a);
        }

        void Finish() {
            if (isRoot) finished = true;
            else { dead = true; TimelineRunner.MarkDirty(); }
        }

        void RunSteps() {
            int guard = 0;
            while (!dead && !finished) {
                switch (state) {
                    case State.WaitTime:
                        if (timer < waitTarget) return;
                        carry = timer - waitTarget;
                        timer = 0f;
                        state = State.Ready; cursor++;
                        break;

                    case State.WaitOps:
                        if (blockingCount > 0) return;
                        carry = waitLeftover == float.MaxValue ? 0f : waitLeftover;
                        state = State.Ready; cursor++;
                        break;

                    case State.WaitCond:
                        if (!cond.Check()) return;
                        cond = null; carry = 0f;
                        state = State.Ready; cursor++;
                        break;

                    case State.Holding:
                        return;

                    default: // Ready
                        if (guard++ >= MaxStepsPerTick) {
                            if (!warnedSpin) {
                                warnedSpin = true;
                                Debug.LogWarning("[PRCAnim] A timeline ran " + MaxStepsPerTick +
                                    " steps in one frame without waiting. Add a Wait/Hold to the loop.");
                            }
                            return;
                        }
                        if (cursor >= def.steps.Count) {
                            if (def.loop && def.steps.Count > 0) { cursor = 0; break; }
                            if (active.Count == 0) Finish();
                            return; // Do で起動した op が残っている間は完了しない
                        }
                        Execute(def.steps[cursor]);
                        break;
                }
            }
        }

        void Execute(Step s) {
            switch (s.kind) {
                case StepKind.Tag:
                    cursor++;
                    break;

                case StepKind.Delay:
                    if (s.time <= 0f) { cursor++; break; }
                    state = State.WaitTime;
                    waitTarget = s.time;
                    timer = carry; carry = 0f;
                    break;

                case StepKind.Cond:
                    if (s.cond.Check()) { cursor++; break; }
                    state = State.WaitCond;
                    cond = s.cond;
                    carry = 0f;
                    break;

                case StepKind.Hold:
                    state = State.Holding;
                    carry = 0f;
                    break;

                case StepKind.Break:
                    cursor = s.target >= 0 ? s.target : def.steps.Count;
                    break;

                case StepKind.Unwatch:
                    watching = false;
                    cursor++;
                    break;

                case StepKind.Call:
                    cursor++; // 先に進める (Call 内で例外が出ても同じ Call を毎フレーム呼び直さない)
                    s.call.Invoke();
                    break;

                case StepKind.Ops:
                    StartOps(s);
                    break;
            }
        }

        void StartOps(Step s) {
            waitLeftover = float.MaxValue;
            Op[] ops = s.ops;
            for (int k = 0; k < ops.Length; k++) {
                Op op = ops[k];
                TimelineRunner.CancelConflicts(op);

                ActiveOp a = TimelineRunner.RentOp();
                a.op = op; a.elapsed = carry; a.blocking = s.blocking; a.cancelled = false; a.child = null;

                bool done;
                float left = 0f;
                if (op is ChildOp co) {
                    Track c = TimelineRunner.StartChild(co.timeline);
                    a.child = c; a.childVersion = c.version;
                    done = c.dead;
                } else {
                    op.Begin(a);
                    done = Evaluate(a, out left);
                }

                if (done) {
                    if (s.blocking && left < waitLeftover) waitLeftover = left;
                    TimelineRunner.ReleaseOp(a);
                } else {
                    active.Add(a);
                    TimelineRunner.Register(a);
                    if (s.blocking) blockingCount++;
                }
            }

            if (blockingCount > 0) {
                state = State.WaitOps;
                carry = 0f;
            } else {
                if (s.blocking && waitLeftover != float.MaxValue) carry = waitLeftover;
                cursor++;
            }
        }
    }

    // ========================================================================
    //  Runner / Hook
    // ========================================================================

    public static class TimelineRunner {

        struct JumpRequest { public IPRCAnim owner; public string tag; }

        internal static readonly List<Track> tracks = new List<Track>(16);
        static readonly HashSet<IPRCAnim> owners = new HashSet<IPRCAnim>();
        static readonly List<IPRCAnim> readBuffer = new List<IPRCAnim>();
        static readonly List<JumpRequest> jumps = new List<JumpRequest>();
        static readonly Stack<Track> trackPool = new Stack<Track>();
        static readonly Stack<ActiveOp> opPool = new Stack<ActiveOp>();
        // 実行中の op を (対象, プロパティ) で引く。新しい op が来たら古い方をキャンセルするための索引
        static readonly Dictionary<OpKey, ActiveOp> activeByKey = new Dictionary<OpKey, ActiveOp>();

        const int SweepIntervalFrames = 120;
        static int sweepCounter;
        static bool dirty;

        public static int TrackCount => tracks.Count;
        internal static int ActiveKeyCount => activeByKey.Count;

        public static void Reset() {
            tracks.Clear();
            owners.Clear();
            jumps.Clear();
            activeByKey.Clear();
            dirty = false;
            sweepCounter = 0;
        }

        internal static void MarkDirty() { dirty = true; }

        public static void QueueJump(IPRCAnim owner, string tag) {
            if (string.IsNullOrEmpty(tag)) return;
            jumps.Add(new JumpRequest { owner = owner, tag = tag });
        }

        /// <summary>PlayerLoop (Update の末尾) から毎フレーム呼ばれる</summary>
        public static void Updater() {
            ProcessJumps();
            float dt = UnityEngine.Time.deltaTime;
            int n = tracks.Count; // このフレームで増える子 Track は次フレームから
            // activeInHierarchy はネイティブ呼び出し。同じ GameObject が続く間 (root と子) は結果を使い回す
            GameObject lastGo = null;
            bool lastActive = false;
            // 後ろから回す: 子 (後から作られる) が先に更新され、親が同フレームで完了を拾える
            for (int i = n - 1; i >= 0; i--) {
                Track t = tracks[i];
                if (t.dead || t.Dormant) continue;
                GameObject go = t.def.objInstance;
                if (go == null) { t.Kill(); continue; } // Unity の == 。'is null' は使わない
                if (!ReferenceEquals(go, lastGo)) { lastGo = go; lastActive = go.activeInHierarchy; }
                if (!lastActive) continue;
                t.Tick(dt);
            }
            if (++sweepCounter >= SweepIntervalFrames) { sweepCounter = 0; SweepDestroyed(); }
            if (dirty) Compact();
        }

        /// <summary>休眠中の Track は Updater で見ないので、破棄された GameObject の分をここで回収する</summary>
        static void SweepDestroyed() {
            for (int i = 0; i < tracks.Count; i++) {
                Track t = tracks[i];
                if (!t.dead && t.def.objInstance == null) t.Kill();
            }
        }

        public static void DisposeExpiredTimeline() {
            for (int i = 0; i < tracks.Count; i++) {
                Track t = tracks[i];
                if (!t.dead && t.def.objInstance == null) t.Kill();
            }
            Compact();
        }

        public static void ReadNewTimeline(Scene scene) {
            foreach (GameObject root in scene.GetRootGameObjects()) {
                root.GetComponentsInChildren(true, readBuffer);
                for (int k = 0; k < readBuffer.Count; k++) {
                    IPRCAnim anim = readBuffer[k];
                    if (owners.Contains(anim)) continue;
                    Timeline tl = anim.Create();
                    if (tl == null) continue;
                    if (tl.owner == null) tl.owner = anim;
                    if (tl.objInstance == null) {
                        Debug.LogWarning("[PRCAnim] Timeline has no GameObject. Create it with this.Fall() / this.Repeat().");
                        continue;
                    }
                    Track t = RentTrack();
                    t.Init(tl, true);
                    tracks.Add(t);
                    owners.Add(anim);
                }
                readBuffer.Clear();
            }
        }

        // ---- 内部 ----------------------------------------------------------

        static void ProcessJumps() {
            if (jumps.Count == 0) return;
            for (int j = 0; j < jumps.Count; j++) {
                JumpRequest req = jumps[j];
                for (int i = 0; i < tracks.Count; i++) {
                    Track t = tracks[i];
                    if (t.dead) continue;
                    if (req.owner != null && !ReferenceEquals(t.def.owner, req.owner)) continue;
                    if (t.def.tags.TryGetValue(req.tag, out int index)) t.JumpTo(index);
                }
            }
            jumps.Clear();
        }

        /// <summary>同じ (対象, プロパティ) で実行中の op があればキャンセルする。O(1)</summary>
        internal static void CancelConflicts(Op incoming) {
            if (incoming.key.target == null) return;
            if (!activeByKey.TryGetValue(incoming.key, out ActiveOp old)) return;
            activeByKey.Remove(incoming.key);
            old.registered = false;
            old.cancelled = true;
            if (old.child != null && old.child.version == old.childVersion) old.child.Kill();
        }

        internal static void Register(ActiveOp a) {
            if (a.op.key.target == null) return;
            activeByKey[a.op.key] = a;
            a.registered = true;
        }

        internal static Track StartChild(Timeline def) {
            Track c = RentTrack();
            c.Init(def, false);
            tracks.Add(c);
            c.Tick(0f); // 最初のステップをこのフレームで実行
            return c;
        }

        static void Compact() {
            dirty = false;
            int w = 0;
            for (int r = 0; r < tracks.Count; r++) {
                Track t = tracks[r];
                if (t.dead) {
                    if (t.isRoot && t.def.owner != null) owners.Remove(t.def.owner);
                    t.Recycle();
                    trackPool.Push(t);
                } else {
                    tracks[w++] = t;
                }
            }
            if (w < tracks.Count) tracks.RemoveRange(w, tracks.Count - w);
        }

        static Track RentTrack() => trackPool.Count > 0 ? trackPool.Pop() : new Track();

        internal static ActiveOp RentOp() => opPool.Count > 0 ? opPool.Pop() : new ActiveOp();

        internal static void ReleaseOp(ActiveOp a) {
            // 自分が辞書に載っている場合だけ外す (後から来た op に置き換わっていたら触らない)
            if (a.registered) {
                if (activeByKey.TryGetValue(a.op.key, out ActiveOp cur) && ReferenceEquals(cur, a))
                    activeByKey.Remove(a.op.key);
                a.registered = false;
            }
            a.op = null; a.child = null;
            opPool.Push(a);
        }
    }

    public static class Hook {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        internal static void Init() {
            // Domain Reload 無効時に前回の状態が残らないように
            TimelineRunner.Reset();

            // Get IPRCAnim from current active Scene
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;

            // Reset PlayerLoop when app exit
            Application.quitting -= OnApplicationQuitting;
            Application.quitting += OnApplicationQuitting;

            // Insert Loop (Update の末尾 = MonoBehaviour.Update の後)
            ULPLSystem loopRoot = ULPLoop.GetDefaultPlayerLoop();
            bool inserted = false;
            for (int i = 0; i < loopRoot.subSystemList.Length; i++) {
                if (loopRoot.subSystemList[i].type != typeof(UnityEngine.PlayerLoop.Update)) continue;
                ULPLSystem[] list = loopRoot.subSystemList[i].subSystemList;
                ULPLSystem[] newList = new ULPLSystem[list.Length + 1];
                Array.Copy(list, newList, list.Length);
                newList[list.Length] = new ULPLSystem {
                    type = typeof(TimelineRunner),
                    updateDelegate = TimelineRunner.Updater
                };
                ULPLSystem updated = loopRoot.subSystemList[i];
                updated.subSystemList = newList;
                loopRoot.subSystemList[i] = updated;
                inserted = true;
                break;
            }
            if (!inserted) {
                Debug.LogError("Failed to insert custom loop into PlayerLoop by any internal error.");
                return;
            }
            ULPLoop.SetPlayerLoop(loopRoot);
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) {
            // DontDestroyOnLoad のオブジェクトは scene の root に含まれないので、既存の Track はそのまま残る
            TimelineRunner.DisposeExpiredTimeline();
            TimelineRunner.ReadNewTimeline(scene);
        }

        private static void OnApplicationQuitting() {
            TimelineRunner.Reset();
            ULPLoop.SetPlayerLoop(ULPLoop.GetDefaultPlayerLoop());
        }
    }
}
