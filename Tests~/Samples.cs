using System;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using PRCAnim;

namespace PRCAnim.Usage {

    public class UnitySingletonSample : MonoBehaviour, IPRCAnim {

        public static UnitySingletonSample Instance { get; private set; }

        public void Awake() {
            if (Instance == null) {
                Instance = this;
                DontDestroyOnLoad(gameObject);
                return;
            }
            // 重複側: Destroy は遅延されるので、その間ランナーに動かされないよう先に非アクティブ化する
            gameObject.SetActive(false);
            Destroy(gameObject);
        }

        private void OnDestroy() {
            if (Instance == this) Instance = null;
        }

        [SerializeField]
        Material mat;

        public Timeline Create() {
            // 順番に実行したいので全部 Wait。Do は並列に走らせたい時だけ使う。
            return this.Repeat()
                .Wait(mat.Set("_Alpha", 0, 1).Ease(Ease.EaseInOutCirc).Time(1.0f))
                .Wait(1.0f)
                .Wait(mat.Set("_Alpha", 1, 0), Ease.EaseInOutCirc, 1.0f);
        }

        public void GoNextScene() {
            SceneManager.LoadScene("Second");
        }

        public void GoBackScene() {
            SceneManager.LoadScene("First");
        }
    }

    public class UnityClickEventSample : MonoBehaviour, IPRCAnim {

        [SerializeField] Image bg;
        [SerializeField] Sprite[] sprites;

        // 注意: `PRCBool isClicked = false; ... isClicked = true;` だと別インスタンスに差し替わり、
        //       Timeline が掴んでいる参照と切れる。参照は固定して Value を書き換えること。
        readonly PRCBool isClicked = new PRCBool(false);

        public Timeline Create() {
            Timeline tl = this.Fall()
                .Tag("Black").Wait(bg.Set(sprites[0]), isClicked.Set(false)).Break()
                .Tag("White").Wait(bg.Set(sprites[1]), isClicked.Set(false)).Break();
            return this.Fall()
                .Splash(tl) // 初回は先頭(Black)から。Jump した時はそのタグから。どちらも Break で下のフェードへ
                .Wait(bg.Set(0, 1), 1.0f);
        }

        public void Update() {
            if (isClicked.Value) return;
            if (Input.GetMouseButtonDown(0)) {
                isClicked.Value = true;
                Timeline.Jump(this, "Black");
            } else if (Input.GetMouseButtonDown(1)) {
                isClicked.Value = true;
                Timeline.Jump(this, "White");
            }
        }
    }

    public class UnityMultipleTrackSample : MonoBehaviour, IPRCAnim {

        [SerializeField] GameObject obj;
        [SerializeField] float distance = 3f;

        public Timeline Create() {
            Vector3 center = obj.transform.position;
            Vector3 right = center + Vector3.right * distance;
            Vector3 left = center + Vector3.left * distance;

            Timeline tl_rot = this.Repeat()
                                  .Wait(obj.Rot(Vector3.zero, new Vector3(0f, 360f, 0f)), Ease.Linear, 4.0f);
            Timeline tl_col = this.Repeat()
                                  .Wait(obj.Col(Color.white, Color.red), Ease.EaseInOutCirc, 1.0f)
                                  .Wait(obj.Col(Color.red, Color.white), Ease.EaseInOutCirc, 1.0f);
            // イベント待ちのトラック。最初は Hold で止まり、Jump されたタグから動く。
            // 各区間の最後で Hold するので、右へ行った後に左へ落ちない。
            Timeline tl_pos = this.Fall()
                                  .Hold()
                                  .Tag("MoveRight").Wait(obj.Pos(right), Ease.EaseInOutCirc, 1.0f).Hold()
                                  .Tag("MoveLeft").Wait(obj.Pos(left), Ease.EaseInOutCirc, 1.0f).Hold();

            // 親は 1 回だけ。子がそれぞれ自分でループする (親が Repeat だと毎フレーム子を作り直す)
            return this.Fall().Do(tl_rot, tl_col, tl_pos);
        }

        bool isClicked = false;

        public void MoveRightLeftToggle() {
            isClicked = !isClicked;
            Timeline.Jump(this, isClicked ? "MoveRight" : "MoveLeft");
        }
    }

}
