using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace ShadowShift
{
    public sealed class StageTransition : MonoBehaviour
    {
        public static readonly Color DarkColor = new Color(0.02f, 0.02f, 0.06f, 1f);

        private static StageTransition instance;
        private static bool incomingFromDarkHold;

        private GameObject curtainObject;
        private Image curtainImage;

        public static bool IsTransitioning { get; private set; }

        public static void TransitionToScene(string scenePath, float darkHoldSeconds = 1f)
        {
            if (IsTransitioning || string.IsNullOrEmpty(scenePath))
                return;

            StageTransition runner = EnsureInstance();
            runner.SetCurtainVisible(true);
            runner.StartCoroutine(runner.LoadAfterDarkHold(scenePath, Mathf.Max(0f, darkHoldSeconds)));
        }

        public static bool ConsumeDarkHold()
        {
            bool value = incomingFromDarkHold;
            incomingFromDarkHold = false;
            return value;
        }

        private static StageTransition EnsureInstance()
        {
            if (instance != null)
                return instance;

            var root = new GameObject("Stage Transition");
            instance = root.AddComponent<StageTransition>();
            DontDestroyOnLoad(root);
            instance.BuildCurtain();
            return instance;
        }

        private void BuildCurtain()
        {
            curtainObject = new GameObject("Dark Curtain", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster), typeof(Image));
            curtainObject.transform.SetParent(transform, false);

            var canvas = curtainObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 1000;

            var rect = (RectTransform)curtainObject.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            curtainImage = curtainObject.GetComponent<Image>();
            curtainImage.color = DarkColor;
            curtainImage.raycastTarget = true;
            curtainObject.SetActive(false);
        }

        private void SetCurtainVisible(bool visible)
        {
            if (curtainObject == null)
                BuildCurtain();

            curtainImage.color = DarkColor;
            curtainObject.SetActive(visible);
        }

        private IEnumerator LoadAfterDarkHold(string scenePath, float darkHoldSeconds)
        {
            IsTransitioning = true;
            incomingFromDarkHold = true;

            AsyncOperation operation = SceneManager.LoadSceneAsync(scenePath);
            if (operation == null)
            {
                incomingFromDarkHold = false;
                SetCurtainVisible(false);
                IsTransitioning = false;
                yield break;
            }

            operation.allowSceneActivation = false;

            float elapsed = 0f;
            while (elapsed < darkHoldSeconds || operation.progress < 0.9f)
            {
                elapsed += Time.unscaledDeltaTime;
                yield return null;
            }

            operation.allowSceneActivation = true;
            while (!operation.isDone)
                yield return null;

            // Wait one frame so the incoming scene's StageIntroController renders its dark veil underneath.
            yield return null;

            incomingFromDarkHold = false;
            SetCurtainVisible(false);
            IsTransitioning = false;
        }
    }
}
