using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShadowShift
{
    [DisallowMultipleComponent]
    public sealed class StageIntroController : MonoBehaviour
    {
        private static readonly int StencilCompId = Shader.PropertyToID("_StencilComp");

        [SerializeField] private Shader veilShader;
        [SerializeField] private Color veilColor = new Color(0.02f, 0.02f, 0.06f, 1f);
        [SerializeField, Min(0f)] private float blackoutDuration = 0.15f;
        [SerializeField, Min(0.01f)] private float lampIgniteDuration = 0.15f;
        [SerializeField, Min(0f)] private float holdDuration = 0.35f;
        [SerializeField, Min(0.01f)] private float sceneRevealDuration = 0.85f;
        [SerializeField] private AudioClip lampOnSound;
        [SerializeField, Range(0f, 1f)] private float lampOnVolume = 0.45f;
        [SerializeField] private int veilSortingOrder = 50;

        private readonly List<(SpriteRenderer renderer, int originalOrder)> lampRenderers = new();
        private LevelSession session;
        private SpotlightRail spotlight;
        private Camera viewCamera;
        private GameObject veilObject;
        private Mesh veilMesh;
        private Material veilMaterial;
        private float elapsed;
        private bool lampLit;

        public bool IsPlaying { get; private set; }

        internal void BeginIntro(LevelSession targetSession)
        {
            if (targetSession == null || targetSession.PrimarySpotlight == null || targetSession.ViewCamera == null || veilShader == null)
                return;

            CleanupIntroObjects(restoreSpotlight: false);

            session = targetSession;
            spotlight = targetSession.PrimarySpotlight;
            viewCamera = targetSession.ViewCamera;

            CollectLampRenderers();
            CreateVeil();

            spotlight.SetPowered(false);
            spotlight.SetBeamStencilWrite(false);

            elapsed = 0f;
            lampLit = false;
            IsPlaying = true;
            UpdateVeilTransform();
        }

        private void Update()
        {
            if (!IsPlaying)
                return;

            elapsed += Time.deltaTime;
            float igniteEnd = blackoutDuration + lampIgniteDuration;
            float revealStart = igniteEnd + holdDuration;
            float totalDuration = revealStart + sceneRevealDuration;

            if (elapsed < blackoutDuration)
                return;

            if (!lampLit)
            {
                lampLit = true;
                spotlight.SetBeamStencilWrite(true);
                spotlight.SetBeamIntensity(0f);
                spotlight.SetPowered(true);
                ElevateLampRenderers();
                veilMaterial.SetFloat(StencilCompId, (float)CompareFunction.NotEqual);
                session.PlayIntroSound(lampOnSound, lampOnVolume);
            }

            if (elapsed < igniteEnd)
            {
                float igniteProgress = (elapsed - blackoutDuration) / lampIgniteDuration;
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

        private void LateUpdate()
        {
            if (IsPlaying)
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

        private void CreateVeil()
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

            veilMaterial = new Material(veilShader) { color = veilColor };
            veilMaterial.SetFloat(StencilCompId, (float)CompareFunction.Always);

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
