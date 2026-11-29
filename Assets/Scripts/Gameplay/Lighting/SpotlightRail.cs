using System;
using System.Collections.Generic;
using UnityEngine;

namespace ShadowShift
{
    [DisallowMultipleComponent]
    public sealed class SpotlightRail : MonoBehaviour
    {
        private const float BeamEdgeTolerance = 0.00001f;
        private const float SurfaceContactTolerance = 0.02f;
        private static readonly int StencilWriteMaskId = Shader.PropertyToID("_StencilWriteMask");

        [SerializeField] private Camera viewCamera;
        [SerializeField] private Transform leftEndpoint;
        [SerializeField] private Transform rightEndpoint;
        [SerializeField, Tooltip("Optional rail slider visual that translates horizontally with the spotlight.")]
        private Transform carriage;
        [SerializeField, Tooltip("Optional child transform where the light cone starts (e.g. inside the lamp hood above the lens). Defaults to this transform.")]
        private Transform beamOrigin;
        [SerializeField] private Shader beamShader;
        [SerializeField] private Color beamTint = new Color(1f, 0.78f, 0.39f, 0.28f);
        [SerializeField, Min(0.01f)] private float beamLength = 9f;
        [SerializeField, Range(1f, 89f)] private float beamHalfAngle = 26f;
        [SerializeField, Tooltip("Enabled rectangular colliders that cast shadows in this beam. Occluders are assumed not to move; enabling or disabling them is detected.")]
        private BoxCollider2D[] beamOccluders = Array.Empty<BoxCollider2D>();

        private float minX;
        private float maxX;
        private float carriageOffsetX;
        private float beamSlope;
        private Vector3 initialPosition;
        private Quaternion initialRotation;
        private Vector2? previousPointerPosition;
        private Mesh beamMesh;
        private Material beamMaterial;
        private MeshRenderer beamRenderer;
        private List<BeamEdge> beamEdges;
        private List<float> beamBreaks;
        private List<Vector3> beamVertices;
        private List<int> beamTriangles;
        private bool edgesCached;
        private bool cachedEdgesValid;
        private Matrix4x4 cachedWorldToBeam;
        private int cachedOccluderMask;
        private int edgesVersion;
        private int meshVersion = -1;

        public Vector3 WorldPosition => transform.position;
        public float BeamLength { get; private set; }
        public float BeamHalfWidth => BeamLength * beamSlope;
        internal bool IsPowered { get; private set; } = true;
        internal Transform Carriage => carriage;
        private bool HasOccluders => beamOccluders != null && beamOccluders.Length > 0;
        private Transform BeamOrigin => beamOrigin != null ? beamOrigin : transform;

        private void Awake()
        {
            minX = Mathf.Min(leftEndpoint.position.x, rightEndpoint.position.x);
            maxX = Mathf.Max(leftEndpoint.position.x, rightEndpoint.position.x);
            BeamLength = Mathf.Max(0f, beamLength);
            beamSlope = Mathf.Tan(Mathf.Clamp(beamHalfAngle, 0f, 89f) * Mathf.Deg2Rad);

            initialPosition = WorldPosition;
            initialPosition.x = Mathf.Clamp(initialPosition.x, minX, maxX);
            initialRotation = transform.rotation;
            if (carriage != null)
                carriageOffsetX = carriage.position.x - WorldPosition.x;
            ResetPosition();
            CreateBeam();
        }

        private void OnDestroy()
        {
            Destroy(beamMesh);
            Destroy(beamMaterial);
        }

        private void LateUpdate()
        {
            if (IsPowered && HasOccluders && BeamLength > 0f)
                UpdateBeamMesh();
        }

        private void CreateBeam()
        {
            GameObject beam = new GameObject("Light Footprint", typeof(MeshFilter), typeof(MeshRenderer));
            beam.transform.SetParent(BeamOrigin, false);

            beamMesh = new Mesh { name = "Spotlight Cone" };
            if (HasOccluders)
                beamMesh.MarkDynamic();

            beamMesh.vertices = new[]
            {
                Vector3.zero,
                new Vector3(BeamHalfWidth, -BeamLength, 0f),
                new Vector3(-BeamHalfWidth, -BeamLength, 0f)
            };
            beamMesh.triangles = new[] { 0, 1, 2 };
            beam.GetComponent<MeshFilter>().sharedMesh = beamMesh;

            beamMaterial = new Material(beamShader) { color = beamTint };
            beamRenderer = beam.GetComponent<MeshRenderer>();
            beamRenderer.sharedMaterial = beamMaterial;
            beamRenderer.sortingOrder = 3;
            beamRenderer.enabled = IsPowered;
        }

        internal void SetPowered(bool powered)
        {
            IsPowered = powered;
            if (beamRenderer != null)
                beamRenderer.enabled = powered;
            if (powered && HasOccluders && BeamLength > 0f)
                UpdateBeamMesh();
        }

        internal void SetBeamStencilWrite(bool enabled)
        {
            if (beamMaterial != null)
                beamMaterial.SetFloat(StencilWriteMaskId, enabled ? 255f : 0f);
        }

        internal void SetBeamIntensity(float factor)
        {
            if (beamMaterial == null)
                return;

            Color color = beamTint;
            color.a *= Mathf.Clamp01(factor);
            beamMaterial.color = color;
        }

        public void BeginControl(Vector2 pointerScreenPosition)
        {
            previousPointerPosition = pointerScreenPosition;
        }

        public void MovePointer(Vector2 pointerScreenPosition)
        {
            Vector2? previous = previousPointerPosition;
            previousPointerPosition = pointerScreenPosition;
            if (!previous.HasValue || previous.Value == pointerScreenPosition)
                return;

            if (!TryProjectPointer(previous.Value, out Vector2 previousWorld)
                || !TryProjectPointer(pointerScreenPosition, out Vector2 currentWorld))
                return;

            // Clamp each delta so moving back from an end stop works immediately.
            Vector3 position = WorldPosition;
            position.x = Mathf.Clamp(position.x + currentWorld.x - previousWorld.x, minX, maxX);
            transform.position = position;
            SyncCarriage();
        }

        public void AimPointer(Vector2 pointerScreenPosition)
        {
            if (!TryProjectPointer(pointerScreenPosition, out Vector2 pointerWorld))
                return;

            Vector2 direction = pointerWorld - (Vector2)WorldPosition;
            if (direction.sqrMagnitude <= BeamEdgeTolerance * BeamEdgeTolerance)
                return;

            float angle = Mathf.Atan2(direction.x, -direction.y) * Mathf.Rad2Deg;
            transform.rotation = Quaternion.Euler(0f, 0f, angle);
        }

        public bool Contains(Vector2 worldPosition)
        {
            if (!IsPowered)
                return false;

            Transform origin = BeamOrigin;
            Vector3 originPosition = origin.position;
            Vector3 local = origin.InverseTransformPoint(new Vector3(worldPosition.x, worldPosition.y, originPosition.z));
            float depth = -local.y;
            bool inBeam = depth >= -BeamEdgeTolerance && depth <= BeamLength + BeamEdgeTolerance
                && Mathf.Abs(local.x) <= depth * beamSlope + BeamEdgeTolerance;
            if (!inBeam)
                return false;

            if (!HasOccluders)
                return true;

            if (!CollectBeamEdges())
                return false;

            if (depth <= BeamEdgeTolerance)
                return true;

            Vector2 ray = new Vector2(local.x / depth, -1f);
            // A player's feet may overlap the face of the platform they are standing on.
            float contactDepth = SurfaceContactTolerance * depth / Vector2.Distance(worldPosition, originPosition);
            return FindNearestEdge(ray, depth - contactDepth) == 0;
        }

        public void ResetPosition()
        {
            transform.SetPositionAndRotation(initialPosition, initialRotation);
            previousPointerPosition = null;
            SyncCarriage();
        }

        private void SyncCarriage()
        {
            if (carriage == null)
                return;

            Vector3 carriagePosition = carriage.position;
            carriagePosition.x = WorldPosition.x + carriageOffsetX;
            carriage.position = carriagePosition;
        }

        private bool TryProjectPointer(Vector2 screenPosition, out Vector2 worldPosition)
        {
            Ray ray = viewCamera.ScreenPointToRay(screenPosition);
            Plane lightPlane = new Plane(Vector3.forward, WorldPosition);
            if (lightPlane.Raycast(ray, out float distance))
            {
                worldPosition = ray.GetPoint(distance);
                return true;
            }

            worldPosition = default;
            return false;
        }

        private bool CollectBeamEdges()
        {
            // Reuse the edges while the lamp pose and the set of active occluders are unchanged.
            Matrix4x4 worldToBeam = BeamOrigin.worldToLocalMatrix;
            int occluderMask = GetActiveOccluderMask();
            if (edgesCached && occluderMask >= 0 && occluderMask == cachedOccluderMask && worldToBeam == cachedWorldToBeam)
                return cachedEdgesValid;

            cachedEdgesValid = BuildBeamEdges(worldToBeam);
            cachedWorldToBeam = worldToBeam;
            cachedOccluderMask = occluderMask;
            edgesCached = true;
            edgesVersion++;
            return cachedEdgesValid;
        }

        private int GetActiveOccluderMask()
        {
            if (beamOccluders.Length > 31)
                return -1; // Too many to track; rebuild every time.

            int mask = 0;
            for (int index = 0; index < beamOccluders.Length; index++)
            {
                if (IsActiveOccluder(beamOccluders[index]))
                    mask |= 1 << index;
            }

            return mask;
        }

        private static bool IsActiveOccluder(BoxCollider2D box)
        {
            if (box == null || !box.enabled || !box.gameObject.activeInHierarchy)
                return false;

            Rigidbody2D body = box.attachedRigidbody;
            return body == null || body.simulated;
        }

        private bool BuildBeamEdges(Matrix4x4 worldToBeam)
        {
            beamEdges ??= new List<BeamEdge>();
            beamEdges.Clear();
            beamEdges.Add(new BeamEdge(new Vector2(-BeamHalfWidth, -BeamLength),
                new Vector2(BeamHalfWidth, -BeamLength)));

            foreach (BoxCollider2D box in beamOccluders)
            {
                if (!IsActiveOccluder(box))
                    continue;

                Matrix4x4 boxToBeam = worldToBeam * box.transform.localToWorldMatrix;
                Vector2 center = boxToBeam.MultiplyPoint3x4(box.offset);
                Vector2 halfSize = box.size * 0.5f;
                Vector2 halfX = boxToBeam.MultiplyVector(new Vector2(halfSize.x, 0f));
                Vector2 halfY = boxToBeam.MultiplyVector(new Vector2(0f, halfSize.y));
                float winding = Cross(halfX, halfY);
                if (winding == 0f)
                    continue;

                Vector2 bottomLeft = center - halfX - halfY;
                Vector2 bottomRight = center + halfX - halfY;
                Vector2 topRight = center + halfX + halfY;
                Vector2 topLeft = center - halfX + halfY;

                int previousCount = beamEdges.Count;
                AddFacingEdge(bottomLeft, bottomRight, winding);
                AddFacingEdge(bottomRight, topRight, winding);
                AddFacingEdge(topRight, topLeft, winding);
                AddFacingEdge(topLeft, bottomLeft, winding);
                if (beamEdges.Count == previousCount)
                    return false; // The source is inside or touching this box.
            }

            return true;
        }

        private void AddFacingEdge(Vector2 start, Vector2 end, float winding)
        {
            if (Cross(start, end) * winding < 0f)
                beamEdges.Add(new BeamEdge(start, end));
        }

        private int FindNearestEdge(Vector2 ray, float depth)
        {
            int nearest = 0;
            for (int index = 1; index < beamEdges.Count; index++)
            {
                BeamEdge edge = beamEdges[index];
                float denominator = Cross(ray, edge.Delta);
                if (denominator == 0f)
                    continue;

                float edgeFraction = Cross(edge.Start, ray) / denominator;
                if (edgeFraction < -BeamEdgeTolerance || edgeFraction > 1f + BeamEdgeTolerance)
                    continue;

                float hitDepth = Cross(edge.Start, edge.Delta) / denominator;
                if (hitDepth >= 0f && hitDepth < depth)
                {
                    nearest = index;
                    depth = hitDepth;
                }
            }

            return nearest;
        }

        private void UpdateBeamMesh()
        {
            bool edgesValid = CollectBeamEdges();
            if (meshVersion == edgesVersion)
                return; // Nothing changed since the last rebuild.

            meshVersion = edgesVersion;
            beamMesh.Clear();
            if (!edgesValid)
                return;

            beamBreaks ??= new List<float>();
            beamVertices ??= new List<Vector3>();
            beamTriangles ??= new List<int>();
            beamBreaks.Clear();
            beamVertices.Clear();
            beamTriangles.Clear();
            beamBreaks.Add(-beamSlope);
            beamBreaks.Add(beamSlope);
            beamVertices.Add(Vector3.zero);

            // The nearest edge can change only where an edge starts, ends or crosses another.
            for (int index = 1; index < beamEdges.Count; index++)
            {
                BeamEdge edge = beamEdges[index];
                AddBeamBreak(edge.Start);
                AddBeamBreak(edge.Start + edge.Delta);
                for (int other = 0; other < index; other++)
                {
                    if (edge.TryIntersect(beamEdges[other], out Vector2 intersection))
                        AddBeamBreak(intersection);
                }
            }

            beamBreaks.Sort();
            for (int index = 1; index < beamBreaks.Count; index++)
            {
                float left = beamBreaks[index - 1];
                float right = beamBreaks[index];
                if (right - left <= BeamEdgeTolerance)
                    continue;

                Vector2 middleRay = new Vector2((left + right) * 0.5f, -1f);
                BeamEdge edge = beamEdges[FindNearestEdge(middleRay, BeamLength)];
                int firstVertex = beamVertices.Count;
                beamVertices.Add(PointOnBeamEdge(left, edge));
                beamVertices.Add(PointOnBeamEdge(right, edge));
                beamTriangles.Add(0);
                beamTriangles.Add(firstVertex + 1);
                beamTriangles.Add(firstVertex);
            }

            beamMesh.SetVertices(beamVertices);
            beamMesh.SetTriangles(beamTriangles, 0);
        }

        private void AddBeamBreak(Vector2 point)
        {
            float depth = -point.y;
            if (depth <= 0f || depth > BeamLength + BeamEdgeTolerance)
                return;

            float slope = point.x / depth;
            if (slope > -beamSlope && slope < beamSlope)
                beamBreaks.Add(slope);
        }

        private Vector2 PointOnBeamEdge(float slope, BeamEdge edge)
        {
            Vector2 ray = new Vector2(slope, -1f);
            float depth = Cross(edge.Start, edge.Delta) / Cross(ray, edge.Delta);
            return ray * Mathf.Clamp(depth, 0f, BeamLength);
        }

        private static float Cross(Vector2 left, Vector2 right) => left.x * right.y - left.y * right.x;

        private readonly struct BeamEdge
        {
            public BeamEdge(Vector2 start, Vector2 end)
            {
                Start = start;
                Delta = end - start;
            }

            public Vector2 Start { get; }
            public Vector2 Delta { get; }

            public bool TryIntersect(BeamEdge other, out Vector2 point)
            {
                point = default;
                float denominator = Cross(Delta, other.Delta);
                if (denominator == 0f)
                    return false;

                Vector2 difference = other.Start - Start;
                float fraction = Cross(difference, other.Delta) / denominator;
                float otherFraction = Cross(difference, Delta) / denominator;
                if (fraction <= 0f || fraction >= 1f || otherFraction <= 0f || otherFraction >= 1f)
                    return false;

                point = Start + Delta * fraction;
                return true;
            }
        }
    }
}
