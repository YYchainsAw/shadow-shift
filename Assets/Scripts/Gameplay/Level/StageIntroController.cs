using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShadowShift
{
    [DisallowMultipleComponent]
    public sealed class StageIntroController : MonoBehaviour
    {
        private static readonly int StencilCompId = Shader.PropertyToID("_StencilComp");

        [Header("Intro")]
        [SerializeField] private Shader veilShader;
        [SerializeField] private Color veilColor = new Color(0.02f, 0.02f, 0.06f, 1f);
        [SerializeField, Min(0f)] private float blackoutDuration = 0.15f;
        [SerializeField, Min(0.01f)] private float lampIgniteDuration = 0.15f;
        [SerializeField, Min(0f)] private float holdDuration = 0.35f;
        [SerializeField, Min(0.01f)] private float sceneRevealDuration = 0.85f;
        [SerializeField] private AudioClip lampOnSound;
        [SerializeField, Range(0f, 1f)] private float lampOnVolume = 0.45f;
        [SerializeField] private int veilSortingOrder = 50;

        [Header("Outro")]
        [SerializeField, Min(0.05f)] private float outroFadeDuration = 0.55f;
        [SerializeField, Min(0f)] private float outroHoldBeforeOff = 0.15f;
        [SerializeField, Min(0f)] private float outroDarkHoldDuration = 1f;

        private readonly List<(SpriteRenderer renderer, int originalOrder)> lampRenderers = new();
        private LevelSession session;
        private SpotlightRail spotlight;
        private Camera viewCamera;
        private GameObject veilObject;
        private Mesh veilMesh;
        private Material veilMaterial;
        private float elapsed;
        private float activeBlackoutDuration;
        private bool lampLit;

        private CanvasGroup outroPanel;
        private float outroPanelStartAlpha;
        private string outroNextScene;
        private float outroElapsed;
        private bool outroLampOff;

        public bool IsPlaying { get; private set; }
        public bool IsPlayingOutro { get; private set; }
        public bool IsBusy => IsPlaying || IsPlayingOutro;

        internal void BeginIntro(LevelSession targetSession)
        {
            bool cameFromDarkHold = StageTransition.ConsumeDarkHold();
            if (targetSession == null || targetSession.PrimarySpotlight == null || targetSession.ViewCamera == null || veilShader == null)
                return;

            CleanupIntroObjects(restoreSpotlight: false);

            session = targetSession;
            spotlight = targetSession.PrimarySpotlight;
            viewCamera = targetSession.ViewCamera;

            CollectLampRenderers();
            CreateVeil(veilColor, CompareFunction.Always);

            spotlight.SetPowered(false);
            spotlight.SetBeamStencilWrite(false);

            activeBlackoutDuration = cameFromDarkHold ? 0.04f : blackoutDuration;
            elapsed = 0f;
            lampLit = false;
            IsPlayingOutro = false;
            IsPlaying = true;
            UpdateVeilTransform();
        }

        internal void BeginOutro(LevelSession targetSession, CanvasGroup uiPanelToFade, string nextScenePath)
        {
            if (IsPlayingOutro)
                return;

            if (targetSession == null || veilShader == null)
            {
                StageTransition.TransitionToScene(nextScenePath, outroDarkHoldDuration);
                return;
            }

            SpotlightRail activeSpotlight = targetSession.ActiveSpotlight != null
                ? targetSession.ActiveSpotlight
                : targetSession.PrimarySpotlight;
            if (activeSpotlight == null || targetSession.ViewCamera == null)
            {
                StageTransition.TransitionToScene(nextScenePath, outroDarkHoldDuration);
                return;
            }

            CleanupIntroObjects(restoreSpotlight: false);

            session = targetSession;
            spotlight = activeSpotlight;
            viewCamera = targetSession.ViewCamera;
            outroPanel = uiPanelToFade;
            outroPanelStartAlpha = uiPanelToFade != null ? uiPanelToFade.alpha : 0f;
            outroNextScene = nextScenePath;

            CollectLampRenderers();
            ElevateLampRenderers();
            spotlight.SetBeamStencilWrite(true);
            spotlight.SetBeamIntensity(1f);
            spotlight.SetPowered(true);

            Color transparentVeil = veilColor;
            transparentVeil.a = 0f;
            CreateVeil(transparentVeil, CompareFunction.NotEqual);

            outroElapsed = 0f;
            outroLampOff = false;
            IsPlaying = false;
            IsPlayingOutro = true;
            UpdateVeilTransform();
        }

        private void Update()
        {
            if (IsPlaying)
                UpdateIntro();
            else if (IsPlayingOutro)
                UpdateOutro();
        }

        private void UpdateIntro()
        {
            elapsed += Time.deltaTime;
            float igniteEnd = activeBlackoutDuration + lampIgniteDuration;
            float revealStart = igniteEnd + holdDuration;
            float totalDuration = revealStart + sceneRevealDuration;

            if (elapsed < activeBlackoutDuration)
                return;

            if (!lampLit)
            {
                lampLit = true;
                spotlight.SetBeamStencilWrite(true);
                spotlight.SetBeamIntensity(0f);
                spotlight.SetPowered(true);
                ElevateLampRenderers();
                veilMaterial.SetFloat(StencilCompId, (float)CompareFunction.NotEqual);
                if (lampOnSound != null)
                    session.PlayIntroSound(lampOnSound, lampOnVolume);
                else
                    GameAudioManager.PlayLampSwitch(1f);
            }

            if (elapsed < igniteEnd)
            {
                float igniteProgress = (elapsed - activeBlackoutDuration) / lampIgniteDuration;
                spotlight.SetBeamIntensity(Mathf.SmoothStep(0f, 1f, igniteProgress));
                return;
            }

            spotlight.SetBeamIntensity(1f);

            if (elapsed < revealStart)
                return;

            if (elapsed < totalDuration)
            {
                float revealProgress = Mathf.Clamp01((elapsed - revealStart) / sceneRevealDuration);
                Color color = veilColor;
                color.a *= 1f - Mathf.SmoothStep(0f, 1f, revealProgress);
                veilMaterial.color = color;
                return;
            }

            CompleteIntro();
        }

        private void UpdateOutro()
        {
            outroElapsed += Time.unscaledDeltaTime;

            if (outroElapsed < outroFadeDuration)
            {
                float t = Mathf.Clamp01(outroElapsed / outroFadeDuration);
                if (outroPanel != null)
                    outroPanel.alpha = Mathf.Lerp(outroPanelStartAlpha, 0f, Mathf.Clamp01(outroElapsed / 0.25f));

                Color color = veilColor;
                color.a *= Mathf.SmoothStep(0f, 1f, t);
                veilMaterial.color = color;
                return;
            }

            if (outroPanel != null)
                outroPanel.alpha = 0f;
            veilMaterial.color = veilColor;

            if (outroElapsed < outroFadeDuration + outroHoldBeforeOff)
                return;

            if (!outroLampOff)
            {
                outroLampOff = true;
                spotlight.SetPowered(false);
                spotlight.SetBeamStencilWrite(false);
                RestoreLampRenderers();
                veilMaterial.SetFloat(StencilCompId, (float)CompareFunction.Always);
                GameAudioManager.PlayLampSwitch(pitch: 0.88f);
                StageTransition.TransitionToScene(outroNextScene, outroDarkHoldDuration);
            }
        }

        private void LateUpdate()
        {
            if (IsBusy)
                UpdateVeilTransform();
        }

        private void OnDestroy()
        {
            CleanupIntroObjects(restoreSpotlight: false);
        }

        private void CompleteIntro()
        {
            CleanupIntroObjects(restoreSpotlight: true);
            IsPlaying = false;
        }

        private void CollectLampRenderers()
        {
            lampRenderers.Clear();
            AddRenderersFrom(spotlight.transform);
            if (spotlight.Carriage != null)
                AddRenderersFrom(spotlight.Carriage);

            lampRenderers.Sort((left, right) => left.originalOrder.CompareTo(right.originalOrder));
        }

        private void AddRenderersFrom(Transform root)
        {
            SpriteRenderer[] renderers = root.GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                SpriteRenderer renderer = renderers[i];
                if (renderer != null)
                    lampRenderers.Add((renderer, renderer.sortingOrder));
            }
        }

        private void ElevateLampRenderers()
        {
            for (int i = 0; i < lampRenderers.Count; i++)
            {
                SpriteRenderer renderer = lampRenderers[i].renderer;
                if (renderer != null)
                    renderer.sortingOrder = veilSortingOrder + 1 + i;
            }
        }

        private void RestoreLampRenderers()
        {
            for (int i = 0; i < lampRenderers.Count; i++)
            {
                (SpriteRenderer renderer, int originalOrder) = lampRenderers[i];
                if (renderer != null)
                    renderer.sortingOrder = originalOrder;
            }

            lampRenderers.Clear();
        }

        private void CreateVeil(Color initialColor, CompareFunction stencilComp)
        {
            veilObject = new GameObject("Stage Intro Veil", typeof(MeshFilter), typeof(MeshRenderer));
            veilObject.transform.SetParent(viewCamera.transform, false);
            veilObject.transform.localPosition = new Vector3(0f, 0f, 5f);

            veilMesh = new Mesh { name = "Stage Intro Veil Quad" };
            veilMesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f),
                new Vector3(0.5f, -0.5f, 0f)
            };
            veilMesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            veilObject.GetComponent<MeshFilter>().sharedMesh = veilMesh;

            veilMaterial = new Material(veilShader) { color = initialColor };
            veilMaterial.SetFloat(StencilCompId, (float)stencilComp);

            var veilRenderer = veilObject.GetComponent<MeshRenderer>();
            veilRenderer.sharedMaterial = veilMaterial;
            veilRenderer.sortingOrder = veilSortingOrder;
        }

        private void UpdateVeilTransform()
        {
            if (veilObject == null || viewCamera == null)
                return;

            float height = viewCamera.orthographicSize * 2.2f;
            float width = height * Mathf.Max(viewCamera.aspect, 1f);
            veilObject.transform.localScale = new Vector3(width, height, 1f);
        }

        private void CleanupIntroObjects(bool restoreSpotlight)
        {
            RestoreLampRenderers();

            if (restoreSpotlight && spotlight != null)
            {
                spotlight.SetBeamStencilWrite(false);
                spotlight.SetBeamIntensity(1f);
                spotlight.SetPowered(true);
            }

            if (veilObject != null)
            {
                Destroy(veilObject);
                veilObject = null;
            }

            if (veilMesh != null)
            {
                Destroy(veilMesh);
                veilMesh = null;
            }

            if (veilMaterial != null)
            {
                Destroy(veilMaterial);
                veilMaterial = null;
            }
        }
    }
}
