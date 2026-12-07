using System.Collections.Generic;
using UnityEngine;

namespace RadiationSimulation
{
    
    
    
    
    
    
    
    
    
    
    
    
    
    
    
    public static class ModelOverlapGuard
    {
        
        public const float ContactTolerance = 0.02f;

        
        
        
        
        
        private const int MaxSubSteps = 64;

        private static readonly List<Collider> ownColliders = new();
        private static readonly List<Bounds> ownBounds = new();
        private static readonly List<Collider> blockers = new();
        private static readonly List<Bounds> blockerBounds = new();

        
        public static float PenetrationDepth(GameObject candidate)
        {
            if (!Prepare(candidate)) return 0f;
            CollectBlockers(candidate, Vector3.zero);
            return DepthAt(Vector3.zero);
        }

        
        public static bool Overlaps(GameObject candidate) => PenetrationDepth(candidate) > 0f;

        
        public static bool TryMove(GameObject target, Vector3 desiredPosition, out Vector3 appliedPosition) =>
            TryMove(target, desiredPosition, true, out appliedPosition);

        
        
        
        
        
        
        
        
        
        
        public static bool TryMove(GameObject target, Vector3 desiredPosition, bool allowSlide, out Vector3 appliedPosition)
        {
            appliedPosition = Vector3.zero;
            if (target == null) return false;
            Transform transform = target.transform;
            Vector3 origin = transform.position;
            appliedPosition = origin;

            
            
            if (!Prepare(target))
            {
                transform.position = desiredPosition;
                appliedPosition = desiredPosition;
                return true;
            }

            CollectBlockers(target, desiredPosition - origin);
            
            
            
            float budget = DepthAt(Vector3.zero);

            Vector3 reached = Advance(origin, desiredPosition, budget);
            if (Moved(reached, origin)) return Commit(transform, reached, ref appliedPosition);
            if (!allowSlide) return false;

            
            reached = Advance(origin, new Vector3(desiredPosition.x, desiredPosition.y, origin.z), budget);
            if (Moved(reached, origin)) return Commit(transform, reached, ref appliedPosition);
            reached = Advance(origin, new Vector3(origin.x, desiredPosition.y, desiredPosition.z), budget);
            if (Moved(reached, origin)) return Commit(transform, reached, ref appliedPosition);
            return false;
        }

        
        
        
        
        
        public static bool IsDosimeterFieldSensor(Transform target)
        {
            bool sensor = false;
            for (Transform node = target; node != null; node = node.parent)
            {
                if (!sensor && node.GetComponent<RadiationDosimeter>() != null) sensor = true;
                if (node.GetComponent<RadiationDosimeterField>() != null) return sensor;
            }
            return false;
        }

        
        private static bool Prepare(GameObject candidate)
        {
            ownColliders.Clear();
            ownBounds.Clear();
            if (candidate == null) return false;
            
            
            Physics.SyncTransforms();
            foreach (Collider collider in candidate.GetComponentsInChildren<Collider>(true))
            {
                if (collider == null || !collider.enabled || collider.isTrigger) continue;
                ownColliders.Add(collider);
                ownBounds.Add(collider.bounds);
            }
            return ownBounds.Count > 0;
        }

        
        private static void CollectBlockers(GameObject candidate, Vector3 offset)
        {
            blockers.Clear();
            blockerBounds.Clear();
            for (int i = 0; i < ownBounds.Count; i++)
            {
                
                
                Bounds swept = Sweep(ownBounds[i], offset);
                Collider[] hits = Physics.OverlapBox(swept.center, swept.extents, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
                for (int h = 0; h < hits.Length; h++)
                {
                    Collider hit = hits[h];
                    if (!IsBlockingModel(hit, candidate) || blockers.Contains(hit)) continue;
                    blockers.Add(hit);
                    blockerBounds.Add(hit.bounds);
                }
            }
        }

        
        
        
        
        
        private static bool IsBlockingModel(Collider hit, GameObject candidate)
        {
            if (hit == null || !hit.enabled || hit.isTrigger) return false;
            Transform hitTransform = hit.transform;
            if (hitTransform.IsChildOf(candidate.transform) || candidate.transform.IsChildOf(hitTransform)) return false;
            if (hit.GetComponentInParent<RadiationInteractionHandle>() != null) return false;
            if (hit.GetComponentInParent<RadiationParticle>() != null) return false;
            // Dosimeters still measure radiation as volumes, but their solid
            // colliders must stop dragged objects just like other visible models.
            
            
            
            
            
            return true;
        }

        
        private static float DepthAt(Vector3 offset)
        {
            float deepest = 0f;
            for (int i = 0; i < ownColliders.Count; i++)
            {
                Bounds own = Shift(ownBounds[i], offset);
                for (int j = 0; j < blockerBounds.Count; j++)
                {
                    float depth = Penetration(ownColliders[i], own, offset, blockers[j], blockerBounds[j]);
                    if (depth > deepest) deepest = depth;
                }
            }
            return deepest;
        }

        private static float Penetration(Collider own, Bounds ownBounds, Vector3 offset, Collider other, Bounds otherBounds)
        {
            
            
            
            float tolerance = ContactTolerance * Mathf.Min(SmallestExtent(ownBounds), SmallestExtent(otherBounds));
            // One primitive/convex collider is enough for ComputePenetration.
            // Do not treat the entire bounds of a concave room as a solid box.
            if (!SupportsPenetration(own) && !SupportsPenetration(other))
                return BoundsPenetration(ownBounds, otherBounds, tolerance);

            
            
            Vector3 ownPosition = own.transform.position + offset;
            if (Physics.ComputePenetration(own, ownPosition, own.transform.rotation,
                    other, other.transform.position, other.transform.rotation, out _, out float distance))
                return distance > tolerance ? distance : 0f;
            return 0f;
        }

        
        private static bool SupportsPenetration(Collider collider) => collider is not MeshCollider mesh || mesh.convex;

        
        private static float BoundsPenetration(Bounds own, Bounds other, float tolerance)
        {
            Vector3 overlap = Vector3.Min(own.max, other.max) - Vector3.Max(own.min, other.min);
            float depth = Mathf.Min(overlap.x, Mathf.Min(overlap.y, overlap.z));
            return depth > tolerance ? depth : 0f;
        }

        
        
        
        
        
        private static Vector3 Advance(Vector3 origin, Vector3 destination, float budget)
        {
            Vector3 delta = destination - origin;
            float distance = delta.magnitude;
            if (distance <= 0.000001f) return destination;
            float step = Mathf.Max(0.0001f, 0.5f * SmallestOwnExtent());
            // Limit travel per call, not sampling density: spreading 64 samples
            // across an arbitrarily long cursor jump can skip thin obstacles.
            float travel = Mathf.Min(distance, step * MaxSubSteps);
            int steps = Mathf.Clamp(Mathf.CeilToInt(travel / step), 1, MaxSubSteps);
            Vector3 movement = delta * (travel / distance);
            Vector3 reached = origin;
            for (int i = 1; i <= steps; i++)
            {
                Vector3 position = origin + movement * ((float)i / steps);
                if (DepthAt(position - origin) > budget) break;
                reached = position;
            }
            return reached;
        }

        private static bool Commit(Transform transform, Vector3 position, ref Vector3 appliedPosition)
        {
            transform.position = position;
            appliedPosition = position;
            
            
            Physics.SyncTransforms();
            return true;
        }

        private static bool Moved(Vector3 reached, Vector3 origin) => (reached - origin).sqrMagnitude > 1e-10f;

        private static Bounds Shift(Bounds bounds, Vector3 offset)
        {
            bounds.center += offset;
            return bounds;
        }

        
        private static Bounds Sweep(Bounds bounds, Vector3 offset)
        {
            Bounds swept = bounds;
            swept.center += offset * 0.5f;
            swept.extents += new Vector3(Mathf.Abs(offset.x), Mathf.Abs(offset.y), Mathf.Abs(offset.z)) * 0.5f;
            return swept;
        }

        private static float SmallestExtent(Bounds bounds)
        {
            Vector3 size = bounds.size;
            return Mathf.Min(size.x, Mathf.Min(size.y, size.z));
        }

        
        private static float SmallestOwnExtent()
        {
            float smallest = float.PositiveInfinity;
            foreach (Bounds bounds in ownBounds)
                smallest = Mathf.Min(smallest, SmallestExtent(bounds));
            return float.IsPositiveInfinity(smallest) ? 0f : smallest;
        }
    }
}