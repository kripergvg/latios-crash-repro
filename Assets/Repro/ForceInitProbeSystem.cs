using Latios.Kinemation;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Transforms;
using UnityEngine;

namespace Repro
{
    /// <summary>
    /// Runs at the END of TransformSystemGroup (OrderLast) — i.e. AFTER the point where
    /// ForceInitializeUninitializedOptimizedSkeletonsSystem runs — and reports every optimized skeleton that is present
    /// but NOT yet bound (i.e. has no DependentSkinnedMesh buffer).
    ///
    /// ForceInit's job signature requires a DynamicBuffer&lt;DependentSkinnedMesh&gt; parameter, so its query can only
    /// match already-bound skeletons. A skeleton instantiated at runtime during (or after) SimulationSystemGroup is not
    /// bound until Kinemation's render sync point in PresentationSystemGroup — after TransformSystemGroup — so at this
    /// point it has no DependentSkinnedMesh and ForceInit CANNOT initialize it. Because this probe runs after ForceInit
    /// and STILL finds the skeleton unbound, it proves ForceInit did not (and cannot) touch it. On stock Latios the
    /// skeleton is then bound and skinned that same frame with a still-compressed buffer, and the crash follows.
    ///
    /// This is what makes "spawn before TransformSystemGroup so ForceInit handles it" insufficient for runtime/netcode
    /// spawns: spawn timing is not the issue — BIND timing is.
    /// </summary>
    [WorldSystemFilter(WorldSystemFilterFlags.Default)]
    [UpdateInGroup(typeof(TransformSystemGroup), OrderLast = true)]
    public partial struct ForceInitProbeSystem : ISystem
    {
        private EntityQuery _unboundSkeletons;

        public void OnCreate(ref SystemState state)
        {
            // Optimized skeletons that exist but are not yet bound: they have OptimizedBoneTransform + SkeletonRootTag
            // but NOT the DependentSkinnedMesh buffer that ForceInit (and skinning) key off of.
            _unboundSkeletons = new EntityQueryBuilder(Allocator.Temp)
                .WithAll<SkeletonRootTag, OptimizedBoneTransform>()
                .WithNone<DependentSkinnedMesh>()
                .Build(ref state);
        }

        public void OnUpdate(ref SystemState state)
        {
            if (_unboundSkeletons.IsEmpty)
                return;

            var entities = _unboundSkeletons.ToEntityArray(Allocator.Temp);
            var em       = state.EntityManager;
            var first    = entities[0];
            var len      = em.GetBuffer<OptimizedBoneTransform>(first).Length;

            Debug.LogWarning(
                $"[ForceInitProbe @ TransformSystemGroup] {entities.Length} optimized skeleton(s) present but UNBOUND " +
                $"(no DependentSkinnedMesh). OptimizedBoneTransform.Length={len} (compressed; expanded would be x6). " +
                $"ForceInitializeUninitializedOptimizedSkeletonsSystem requires DependentSkinnedMesh, so it does NOT " +
                $"match these. They will bind + skin at the render sync point (after TransformSystemGroup) this frame.");

            entities.Dispose();
        }
    }
}
