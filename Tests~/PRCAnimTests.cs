using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using PRCAnim;
using PRCAnim.Usage;
using ULPLoop = UnityEngine.LowLevel.PlayerLoop;

namespace PRCAnimTests {

    class ProbeAnim : MonoBehaviour, IPRCAnim {
        public Func<ProbeAnim, Timeline> build;
        public bool ready;
        public Timeline Create() => build(this);
    }

    static class Program {
        static int pass, fail;

        static void Check(bool ok, string name) {
            if (ok) pass++; else fail++;
            Console.WriteLine((ok ? "  PASS  " : "  FAIL  ") + name);
        }
        static bool Near(float a, float b, float tol = 0.03f) => Math.Abs(a - b) <= tol;

        static void Frame(float dt = 0.01f) { UnityEngine.Time.deltaTime = dt; ULPLoop.RunUpdate(); }
        static void Run(int frames, float dt = 0.01f, Action each = null) {
            for (int i = 0; i < frames; i++) { each?.Invoke(); Frame(dt); }
        }

        static void NewScene() {
            Input.mouse0 = Input.mouse1 = false;
            Scene.roots.Clear();
            Hook.Init();
        }
        static void Load() => SceneManager.RaiseLoaded();

        static T Field<T>(object o, string name) =>
            (T)o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance).GetValue(o);
        static void SetField(object o, string name, object v) =>
            o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance).SetValue(o, v);

        static ProbeAnim Probe(Func<ProbeAnim, Timeline> build) {
            GameObject go = new GameObject();
            ProbeAnim p = go.AddComponent<ProbeAnim>();
            p.build = build;
            Scene.roots.Add(go);
            return p;
        }

        static int Main() {
            Test_DoVsWait();
            Test_TimeCarry();
            Test_Cond();
            Test_ChildWait();
            Test_Sample1_Singleton();
            Test_Sample2_Click();
            Test_Sample3_Tracks();
            Test_JumpKeepsDo();
            Test_Conflict();
            Test_SpinGuard();
            Test_Destroy();
            Test_Watch();
            Test_Dormant();
            Test_KeyRegistryHygiene();
            Test_LocalPosAndGraphicColor();
            Test_NoAlloc();
            Console.WriteLine();
            Console.WriteLine($"{pass} passed, {fail} failed");
            return fail == 0 ? 0 : 1;
        }

        // ---------------------------------------------------------------
        static void Test_DoVsWait() {
            Console.WriteLine("[Do は待たない / Wait は待つ]");
            NewScene();
            Material mA = new Material(), mB = new Material();
            PRCBool afterDo = new PRCBool(), afterWait = new PRCBool();
            Probe(p => p.Fall().Do(mA.Set("a", 0, 1), 1.0f).Do(afterDo.Set(true)));
            Probe(p => p.Fall().Wait(mB.Set("b", 0, 1), 1.0f).Do(afterWait.Set(true)));
            Load();
            Run(20); // ~0.19s
            Check(afterDo.Value, "Do(1秒のtween) の直後の命令が即実行される");
            Check(Near(mA.GetFloat("a"), 0.19f, 0.05f), "Do で起動した tween は並行して進んでいる");
            Check(!afterWait.Value, "Wait(1秒のtween) の次の命令はまだ実行されない");
            Run(70); // ~0.89s
            Check(!afterWait.Value, "0.9 秒時点でもまだ待っている");
            Run(20);
            Check(afterWait.Value, "tween 完了後に次の命令が実行される");
            Check(Near(mB.GetFloat("b"), 1f), "tween は最終値で終わる");
        }

        static void Test_TimeCarry() {
            Console.WriteLine("[余り時間の持ち越し]");
            NewScene();
            PRCBool done = new PRCBool();
            Probe(p => p.Fall().Wait(0.25f).Wait(0.25f).Wait(0.25f).Wait(0.25f).Do(done.Set(true)));
            Load();
            int f = 0;
            while (!done.Value && f < 50) { Frame(0.1f); f++; }
            // 持ち越し無し: 各 Wait が 0.3 秒かかり 13 フレーム目。あり: 11 フレーム前後
            Check(f <= 12 && f >= 10, $"dt=0.1 で 0.25s x4 が約 1.0 秒で終わる (frame={f})");
        }

        static void Test_Cond() {
            Console.WriteLine("[Wait(条件)]");
            NewScene();
            PRCBool a = new PRCBool(), b = new PRCBool(), gate = new PRCBool();
            bool captured = false;
            ProbeAnim p1 = Probe(p => p.Fall().Wait(p, static x => x.ready).Do(a.Set(true)));
            Probe(p => p.Fall().Wait(() => captured).Do(b.Set(true)));
            Probe(p => p.Fall().Wait(gate).Do(new PRCBool().Set(true)));
            Load();
            Run(50);
            Check(!a.Value && !b.Value, "条件が false の間は進まない");
            p1.ready = true; captured = true;
            Frame();
            Check(a.Value, "Wait(state, static lambda): 条件成立で進む");
            Check(b.Value, "Wait(Func<bool>): 条件成立で進む");
        }

        static void Test_ChildWait() {
            Console.WriteLine("[子 Timeline: Do / Wait]");
            NewScene();
            PRCBool childDone = new PRCBool(), afterDo = new PRCBool(), afterWait = new PRCBool();
            Probe(p => {
                Timeline child = p.Fall().Wait(0.5f).Do(childDone.Set(true));
                return p.Fall().Do(child).Do(afterDo.Set(true));
            });
            Probe(p => {
                Timeline child = p.Fall().Wait(0.5f);
                return p.Fall().Wait(child).Do(afterWait.Set(true));
            });
            Load();
            Run(10);
            Check(afterDo.Value && !childDone.Value, "Do(child): 子の完了を待たずに親が進む");
            Check(!afterWait.Value, "Wait(child): 子が終わるまで親は止まる");
            Run(50);
            Check(childDone.Value, "子は並行して最後まで動く");
            Check(afterWait.Value, "Wait(child): 完了後に親が進む");
        }

        static void Test_Sample1_Singleton() {
            Console.WriteLine("[Sample1: Singleton + Repeat のフェード]");
            NewScene();
            Material mat = new Material();
            GameObject go = new GameObject();
            UnitySingletonSample s = go.AddComponent<UnitySingletonSample>();
            SetField(s, "mat", mat);
            s.Awake();
            Scene.roots.Add(go);
            Load();
            Frame();
            Check(Near(mat.GetFloat("_Alpha"), 0f), "開始時 alpha=0");
            Run(50);  Check(Near(mat.GetFloat("_Alpha"), 0.5f), "0.5s: フェードイン途中 0.5");
            Run(100); Check(Near(mat.GetFloat("_Alpha"), 1f),   "1.5s: Wait(1.0) 中は 1 のまま");
            Run(100); Check(Near(mat.GetFloat("_Alpha"), 0.5f), "2.5s: フェードアウト途中 0.5");
            Run(100); Check(Near(mat.GetFloat("_Alpha"), 0.5f), "3.5s: ループして再びフェードイン途中 (自分を踏まない)");
            Run(2700); // 30.5s → 30.5 mod 3 = 0.5
            Check(Near(mat.GetFloat("_Alpha"), 0.5f, 0.04f), "30 秒後もズレない (持ち越しが効いている)");

            // 重複 Singleton
            GameObject dup = new GameObject();
            UnitySingletonSample s2 = dup.AddComponent<UnitySingletonSample>();
            SetField(s2, "mat", new Material());
            s2.Awake();
            Scene.roots.Clear(); Scene.roots.Add(dup);
            int before = TimelineRunner.TrackCount;
            Load();
            Frame();
            Check(!dup.activeInHierarchy, "重複 Singleton は非アクティブ化される");
            UnityEngine.Object.FlushDestroy();
            Frame();
            Check(TimelineRunner.TrackCount == before, "重複側の Track は破棄後に回収される");
            float a0 = mat.GetFloat("_Alpha");
            Run(10);
            Check(Math.Abs(mat.GetFloat("_Alpha") - a0) > 0.01f, "本体は動き続ける");
        }

        static void Test_Sample2_Click() {
            Console.WriteLine("[Sample2: Splash + Jump + Break]");
            NewScene();
            GameObject go = new GameObject();
            Image img = go.AddComponent<Image>();
            UnityClickEventSample s = go.AddComponent<UnityClickEventSample>();
            Sprite s0 = new Sprite { name = "black" }, s1 = new Sprite { name = "white" };
            SetField(s, "bg", img);
            SetField(s, "sprites", new[] { s0, s1 });
            Scene.roots.Add(go);
            Load();
            PRCBool isClicked = Field<PRCBool>(s, "isClicked");

            Run(2, 0.01f, s.Update);
            Check(img.sprite == s0, "初回は Black から実行され、Break で White に落ちない");
            Run(50, 0.01f, s.Update);
            Check(Near(img.color.a, 0.5f, 0.08f), "Splash の後ろのフェードが走っている");

            Input.mouse1 = true; Run(1, 0.01f, s.Update); Input.mouse1 = false;
            Run(3, 0.01f, s.Update);
            Check(img.sprite == s1, "右クリック → White (Black に戻らない)");
            Check(!isClicked.Value, "Jump 後に Set(false) が効いている (Update 側の true が先、Runner が後)");
            Check(img.color.a < 0.1f, "Jump で待機中のフェードが打ち切られ、先頭からやり直す");

            Run(30, 0.01f, s.Update);
            Input.mouse0 = true; Run(1, 0.01f, s.Update); Input.mouse0 = false;
            Run(3, 0.01f, s.Update);
            Check(img.sprite == s0, "フェード途中で左クリック → Black");

            Run(300, 0.01f, s.Update);
            Check(Near(img.color.a, 1f), "最後まで終わると alpha=1");
            Input.mouse1 = true; Run(1, 0.01f, s.Update); Input.mouse1 = false;
            Run(3, 0.01f, s.Update);
            Check(img.sprite == s1 && img.color.a < 0.1f, "完了済みの root も Jump で復帰して再実行される");

            // 連打: isClicked が true の間は無視される (Update の仕様)
            Input.mouse0 = true; Run(1, 0.01f, s.Update); Input.mouse1 = true; Run(1, 0.01f, s.Update);
            Input.mouse0 = Input.mouse1 = false;
            Run(3, 0.01f, s.Update);
            Check(img.sprite == s0, "同一フレーム近傍の連打は最初の1回だけ");
        }

        static void Test_Sample3_Tracks() {
            Console.WriteLine("[Sample3: 複数トラック + Hold]");
            NewScene();
            GameObject host = new GameObject();
            GameObject obj = new GameObject();
            obj.AddComponent<Renderer>();
            UnityMultipleTrackSample s = host.AddComponent<UnityMultipleTrackSample>();
            SetField(s, "obj", obj);
            Scene.roots.Add(host);
            Load();

            Run(51);
            var rend = obj.GetComponent<Renderer>();
            Check(Near(rend.material.color.g, 0.5f, 0.05f), "色トラック: 0.5s で white→red の中間 (g=0.5)");
            Check(Near(obj.transform.eulerAngles.y, 45f, 3f), "回転トラック: 0.5s で約 45°");
            Run(50);
            Check(Near(obj.transform.eulerAngles.y, 90f, 4f), "回転トラックが並行して動く (1s で約 90°)");
            Check(obj.transform.position.x == 0f, "Pos トラックは Hold で待機中 (動かない)");
            Run(400);
            Check(Near(obj.transform.eulerAngles.y, 90f, 6f), "5s 後: 4 秒周期でループしている (90° 付近)");

            s.MoveRightLeftToggle();
            Run(110);
            Check(Near(obj.transform.position.x, 3f, 0.01f), "Jump(MoveRight) → 右へ移動して止まる");
            Run(300);
            Check(Near(obj.transform.position.x, 3f, 0.01f), "Hold なので左へ落ちない");

            s.MoveRightLeftToggle();
            Run(50);
            float mid = obj.transform.position.x;
            Check(mid < 3f && mid > -3f, "Jump(MoveLeft) → 左へ移動中 (現在値から開始)");
            s.MoveRightLeftToggle(); // 移動途中で逆向きに切替
            Run(110);
            Check(Near(obj.transform.position.x, 3f, 0.01f), "移動途中の Jump で打ち切って、現在値から目的地へ");
            float y1 = obj.transform.eulerAngles.y;
            Run(50);
            float dy = (obj.transform.eulerAngles.y - y1 + 360f) % 360f;
            Check(Near(dy, 45f, 3f), "回転は Jump の影響を受けず継続 (0.5s で +45°)");
        }

        static void Test_JumpKeepsDo() {
            Console.WriteLine("[Jump: Wait は打ち切り / Do は継続]");
            NewScene();
            Material m = new Material();
            PRCBool reached = new PRCBool();
            ProbeAnim p = Probe(x => x.Fall()
                .Do(m.Set("k", 0, 1), 1.0f)            // 非ブロッキング
                .Wait(10.0f)                           // ここで長く待つ
                .Do(new PRCBool().Set(true))
                .Tag("A").Do(reached.Set(true)).Hold());
            Load();
            Run(30);
            Timeline.Jump(p, "A");
            Run(5);
            Check(reached.Value, "Jump 先へ移動して続きが実行される");
            Run(80);
            Check(Near(m.GetFloat("k"), 1f), "Do で起動した tween は Jump されても最後まで動く");
        }

        static void Test_Conflict() {
            Console.WriteLine("[同一プロパティの競合]");
            NewScene();
            Material m = new Material();
            Probe(p => p.Fall().Wait(m.Set("x", 0, 10), 2.0f));
            Probe(p => p.Fall().Wait(0.5f).Wait(m.Set("x", 100, 200), 1.0f));
            Load();
            Run(40);
            Check(m.GetFloat("x") < 10f, "0.4s: 先発の tween が動いている");
            Run(70);
            Check(m.GetFloat("x") > 100f, "後発が来た後は後発だけが書く");
            Run(300);
            Check(Near(m.GetFloat("x"), 200f, 0.01f), "先発が復活して上書きしない");
        }

        static void Test_SpinGuard() {
            Console.WriteLine("[1周で待たない Repeat]");
            NewScene();
            Debug.warnings.Clear();
            PRCBool flag = new PRCBool();
            Probe(p => p.Repeat().Do(flag.Set(true)));
            Load();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Run(60);
            Check(sw.ElapsedMilliseconds < 500, "フリーズせず戻ってくる");
            Check(Debug.warnings.Exists(w => w.Contains("without waiting")), "警告が出る");
        }

        static void Test_Destroy() {
            Console.WriteLine("[GameObject 破棄]");
            NewScene();
            Material m = new Material();
            ProbeAnim p = Probe(x => {
                Timeline child = x.Repeat().Wait(0.1f);
                return x.Fall().Do(child).Wait(m.Set("d", 0, 1), 5f);
            });
            Load();
            Run(10);
            int n = TimelineRunner.TrackCount;
            Check(n == 2, "root + 子 の 2 Track");
            UnityEngine.Object.Destroy(p.gameObject);
            UnityEngine.Object.FlushDestroy();
            Frame();
            Check(TimelineRunner.TrackCount == 0, "破棄すると root も子も回収される");
        }

        static void Test_Watch() {
            Console.WriteLine("[Watch: 条件が false→true になった瞬間に Jump]");
            // エッジ駆動
            NewScene();
            PRCBool trig = new PRCBool(); int hits = 0;
            Probe(x => x.Fall().Watch(trig, "A").Hold().Tag("A").Call(() => hits++).Hold());
            Load();
            Run(5);
            Check(hits == 0, "条件が false の間は動かない");
            trig.Value = true; Run(3);
            Check(hits == 1, "true になった瞬間に 1 回 Jump する");
            Run(50);
            Check(hits == 1, "true のままでは繰り返し発火しない");
            trig.Value = false; Run(3); trig.Value = true; Run(3);
            Check(hits == 2, "false→true を繰り返すたびに発火する");

            // 優先順位
            NewScene();
            PRCBool f1 = new PRCBool(), f2 = new PRCBool(); int a = 0, b = 0;
            Probe(x => x.Fall().Watch(f1, "A").Watch(f2, "B")
                .Hold().Tag("A").Call(() => a++).Hold().Tag("B").Call(() => b++).Hold());
            Load(); Run(3);
            f1.Value = true; f2.Value = true; Run(5);
            Check(a == 1 && b == 0, "同時に成立したら先に書いた方が勝つ");
            Run(20);
            Check(b == 0, "負けた方の変化は後から発火しない");

            // Unwatch + 休眠
            NewScene();
            PRCBool t2 = new PRCBool(); int h2 = 0;
            Probe(x => x.Fall().Watch(t2, "A").Hold().Tag("A").Unwatch().Call(() => h2++).Hold());
            Load(); Run(3);
            t2.Value = true; Run(3);
            Check(h2 == 1, "Jump して Unwatch まで実行される");
            int before = GameObject.ActiveQueries;
            t2.Value = false; Run(3); t2.Value = true; Run(30);
            Check(h2 == 1, "Unwatch 後は発火しない");
            Check(GameObject.ActiveQueries == before, "Unwatch + Hold の Track は休眠に戻る (Unity 呼び出し 0)");

            // 監視中の Hold は休眠しない
            NewScene();
            PRCBool t3 = new PRCBool(); int h3 = 0;
            Probe(x => x.Fall().Watch(t3, "A").Hold().Tag("A").Call(() => h3++).Hold());
            Load(); Run(200);
            t3.Value = true; Run(3);
            Check(h3 == 1, "Watch 中の Hold は休眠せず、200 フレーム後でも反応する");

            // 完了済み root の復帰
            NewScene();
            PRCBool t4 = new PRCBool(); int h4 = 0;
            Probe(x => x.Fall().Tag("A").Call(() => h4++).Watch(t4, "A"));
            Load(); Run(10);
            Check(h4 == 1, "最初の 1 回は普通に実行され、root は完了する");
            t4.Value = true; Run(3);
            Check(h4 == 2, "完了済みの root も Watch で復帰する");

            // Splash で Watch も展開される
            NewScene();
            PRCBool t5 = new PRCBool(); int h5 = 0, after = 0;
            Probe(x => {
                Timeline child = x.Fall().Watch(t5, "S").Hold().Tag("S").Call(() => h5++).Break();
                return x.Fall().Splash(child).Call(() => after++).Hold();
            });
            Load(); Run(5);
            Check(after == 0, "Splash 先頭の Hold で止まっている");
            t5.Value = true; Run(5);
            Check(h5 == 1 && after == 1, "Splash された Watch が効き、Break で親の続きへ抜ける");

            // 存在しないタグ
            NewScene();
            Debug.warnings.Clear();
            PRCBool t6 = new PRCBool();
            Probe(x => x.Fall().Watch(t6, "Nope").Hold());
            Load(); Run(3); t6.Value = true; Run(5);
            Check(Debug.warnings.Exists(w => w.Contains("Nope")), "存在しないタグは警告 (落ちない)");
        }

        static void Test_Dormant() {
            Console.WriteLine("[休眠 (Hold / 完了済み) と Unity 呼び出し]");
            NewScene();
            for (int i = 0; i < 500; i++) Probe(x => x.Fall().Hold());
            Probe(x => x.Fall().Do(new PRCBool().Set(true)));          // すぐ完了する root
            Load();
            Run(5);
            int before = GameObject.ActiveQueries;
            Run(20);
            Check(GameObject.ActiveQueries - before == 0, "Hold 待機 500 + 完了済み 1 で activeInHierarchy の呼び出しが 0 回");

            // 動いている Track は GameObject ごとに 1 フレーム 1 回
            NewScene();
            Material m = new Material();
            Probe(x => { Timeline c1 = x.Repeat().Wait(0.1f); Timeline c2 = x.Repeat().Wait(0.1f); return x.Fall().Do(c1, c2).Wait(m.Set("q", 0, 1), 100f); });
            Load();
            Run(5);
            before = GameObject.ActiveQueries;
            Run(20);
            Check(GameObject.ActiveQueries - before == 20, $"root + 子 2 本 (同一 GameObject) で 1 フレーム 1 回 (20 フレームで {GameObject.ActiveQueries - before} 回)");

            // 休眠中に破棄された分は掃除で回収される
            NewScene();
            ProbeAnim p = Probe(x => x.Fall().Hold());
            Load();
            Run(5);
            UnityEngine.Object.Destroy(p.gameObject);
            UnityEngine.Object.FlushDestroy();
            Run(130);
            Check(TimelineRunner.TrackCount == 0, "休眠中に破棄された GameObject の Track は 120 フレーム以内に回収される");

            // 休眠中でも Jump で復帰
            NewScene();
            PRCBool woke = new PRCBool();
            ProbeAnim q = Probe(x => x.Fall().Hold().Tag("W").Do(woke.Set(true)).Hold());
            Load();
            Run(10);
            Check(!woke.Value, "Hold 中は動かない");
            Timeline.Jump(q, "W");
            Run(2);
            Check(woke.Value, "休眠中の Track も Jump で復帰する");
        }

        static void Test_KeyRegistryHygiene() {
            Console.WriteLine("[競合辞書が残らない]");
            NewScene();
            Material m = new Material();
            Probe(x => x.Fall().Wait(m.Set("x", 0, 10), 2.0f));
            Probe(x => x.Fall().Wait(0.5f).Wait(m.Set("x", 100, 200), 1.0f));
            Load();
            Run(1); // root は最初の Tick で開始する
            Check(TimelineRunner.ActiveKeyCount == 1, "開始直後: 実行中の op は 1 つ分だけ登録");
            Run(300);
            Check(TimelineRunner.ActiveKeyCount == 0, "全て完了したら辞書は空 (キャンセルされた側も残らない)");

            NewScene();
            Material m2 = new Material();
            ProbeAnim p = Probe(x => x.Fall().Wait(m2.Set("y", 0, 1), 5.0f).Tag("T").Hold());
            Load();
            Run(10);
            Check(TimelineRunner.ActiveKeyCount == 1, "tween 実行中は 1 つ登録");
            Timeline.Jump(p, "T");
            Run(2);
            Check(TimelineRunner.ActiveKeyCount == 0, "Jump で打ち切られた op は辞書から外れる");

            NewScene();
            Material m3 = new Material();
            ProbeAnim d = Probe(x => x.Fall().Wait(m3.Set("z", 0, 1), 5.0f));
            Load();
            Run(10);
            UnityEngine.Object.Destroy(d.gameObject);
            UnityEngine.Object.FlushDestroy();
            Run(2);
            Check(TimelineRunner.ActiveKeyCount == 0, "GameObject 破棄で辞書も空になる");
        }

        static void Test_LocalPosAndGraphicColor() {
            Console.WriteLine("[LocalPos と Graphic.Col]");
            NewScene();
            GameObject target = new GameObject();
            Image image = target.AddComponent<Image>();
            GameObject mover = new GameObject();
            mover.transform.position = new Vector3(20f, 0f, 0f);
            mover.transform.localPosition = Vector3.zero;
            Probe(p => p.Fall()
                .Wait(image.Col(new Color(0f, 0f, 0f), Color.red), 1f)
                .Wait(mover.LocalPos(new Vector3(10f, 0f, 0f)), 1f));
            Load();
            Run(51);
            Check(Near(image.color.r, 0.5f, 0.05f), "Graphic.Col が Graphic を直接アニメーションする");
            Check(Near(mover.transform.localPosition.x, 0f), "先行する tween 中は LocalPos が開始しない");
            Run(52);
            Run(50);
            Check(mover.transform.localPosition.x > 0f && mover.transform.localPosition.x < 10f,
                "LocalPos が localPosition を補間する");
            Check(Near(mover.transform.position.x, 20f), "LocalPos は world position を変更しない");
            Run(52);
            Check(Near(mover.transform.localPosition.x, 10f), "LocalPos が指定した最終位置に到達する");
        }

        static void Test_NoAlloc() {
            Console.WriteLine("[実行中のアロケーション]");
            NewScene();
            Material mat = new Material();
            GameObject g1 = new GameObject();
            var s1 = g1.AddComponent<UnitySingletonSample>(); SetField(s1, "mat", mat); s1.Awake();
            GameObject g2 = new GameObject();
            Image img = g2.AddComponent<Image>();
            var s2 = g2.AddComponent<UnityClickEventSample>();
            SetField(s2, "bg", img); SetField(s2, "sprites", new[] { new Sprite(), new Sprite() });
            GameObject host = new GameObject(), obj = new GameObject();
            obj.AddComponent<Renderer>();
            var s3 = host.AddComponent<UnityMultipleTrackSample>(); SetField(s3, "obj", obj);
            PRCBool f = new PRCBool();
            ProbeAnim cond = Probe(p => p.Repeat().Wait(p, static x => x.ready).Wait(0.2f).Do(f.Set(true)));
            Scene.roots.Add(g1); Scene.roots.Add(g2); Scene.roots.Add(host);
            Load();

            int tick = 0;
            Action each = () => {
                tick++;
                if (tick % 97 == 0) s3.MoveRightLeftToggle();
                if (tick % 131 == 0) { Input.mouse0 = true; }
                s2.Update(); Input.mouse0 = false;
                cond.ready = (tick / 50) % 2 == 0;
            };
            Run(3000, 0.01f, each); // warm up
            long before = GC.GetAllocatedBytesForCurrentThread();
            Run(6000, 0.01f, each);
            long delta = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(delta == 0, $"6000 フレーム (tween/Jump/Hold/子Track/条件待ち) で GC.Alloc = {delta} bytes");
        }
    }
}
