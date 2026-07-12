using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace Repro
{
    // Baked from the SubScene: a reference to the optimized-skeleton prefab entity to instantiate at runtime.
    public struct SkeletonSpawner : IComponentData
    {
        public Entity Prefab;
        public int    PerFrame;
        public int    MaxTotal;

        // 0 = spawn from PresentationSystemGroup (after TransformSystemGroup).
        // 1 = spawn from SimulationSystemGroup BEFORE TransformSystemGroup (the timing the Latios docs/maintainer
        //     recommend so ForceInitializeUninitializedOptimizedSkeletonsSystem can initialize the skeleton).
        // On stock Latios BOTH modes crash: a runtime-instantiated skeleton is not bound (no DependentSkinnedMesh)
        // until the render sync point in PresentationSystemGroup, so ForceInit (which runs inside TransformSystemGroup
        // and requires DependentSkinnedMesh) never matches it on the spawn frame.
        public int SpawnMode;
    }

    // Authoring placed in a SubScene. `SkeletonPrefab` is a GameObject prefab of a rigged model with
    // "Optimize Game Objects" ON + an Animator + a Kinemation deform material on its SkinnedMeshRenderer.
    public class SkeletonSpawnerAuthoring : MonoBehaviour
    {
        [Tooltip("A baked optimized-skeleton prefab: rigged model with Optimize Game Objects ON + a Kinemation deform material.")]
        public GameObject SkeletonPrefab = null;

        [Tooltip("How many skeletons to instantiate per frame until MaxTotal is reached.")]
        public int PerFrame = 4;

        [Tooltip("Stop after this many so the scene does not grow unbounded (only relevant once the bug is fixed).")]
        public int MaxTotal = 40;

        [Tooltip("0 = spawn from PresentationSystemGroup (after Transform). 1 = spawn from SimulationSystemGroup BEFORE " +
                 "TransformSystemGroup (the maintainer-recommended 'safe' timing). Both crash on stock Latios.")]
        public int SpawnMode = 0;

        private class Baker : Baker<SkeletonSpawnerAuthoring>
        {
            public override void Bake(SkeletonSpawnerAuthoring authoring)
            {
                var e = GetEntity(TransformUsageFlags.None);
                AddComponent(e, new SkeletonSpawner
                {
                    Prefab    = GetEntity(authoring.SkeletonPrefab, TransformUsageFlags.Dynamic),
                    PerFrame  = authoring.PerFrame,
                    MaxTotal  = authoring.MaxTotal,
                    SpawnMode = authoring.SpawnMode
                });
            }
        }
    }

    internal static class SkeletonSpawnHelper
    {
        public static void SpawnGrid(ref EntityManager em, in SkeletonSpawner spawner, ref int spawned)
        {
            for (int i = 0; i < spawner.PerFrame && spawned < spawner.MaxTotal; i++)
            {
                var e = em.Instantiate(spawner.Prefab);
                // Lay the skeletons out in a grid in front of the camera so they are culled-in (and thus skinned).
                var x = (spawned % 8 - 4) * 1.1f;
                var z = spawned / 8 * 1.1f;
                em.SetComponentData(e, LocalTransform.FromPosition(new float3(x, 0f, z)));
                spawned++;
            }
        }
    }

    /// <summary>
    /// Instantiates a baked optimized-skeleton prefab at runtime from the PresentationSystemGroup.
    ///
    /// Because this runs after the frame's initialization/transform passes, each freshly-instantiated skeleton is bound
    /// (at Kinemation's render sync point) and SKINNED the same frame it appears, BEFORE its compressed
    /// OptimizedBoneTransform buffer is expanded (boneCount -> boneCount * 6). SkinningDispatchSystem then reads
    /// boneCount = bufferLength / 6 (too small) and over-indexes the bone array on the virtual-mesh offset path.
    ///
    /// With the Jobs Debugger enabled this throws:
    ///     IndexOutOfRangeException: Index 22 is out of range of '8' Length.
    ///       at SkinningDispatchSystem.WriteBuffersJob.ProcessOptimized (SkinningDispatchSystem.cs:2281)
    /// Otherwise the corrupt bone upload produces a malformed GPU dispatch and a hard D3D11 device reset.
    ///
    /// A small one-time burst is enough to trigger it deterministically; MaxTotal simply stops the spawn so that, once
    /// the framework bug is fixed, the scene holds a fixed set of skeletons that render cleanly with no errors.
    /// </summary>
    [WorldSystemFilter(WorldSystemFilterFlags.Default)]
    [UpdateInGroup(typeof(PresentationSystemGroup))]
    public partial struct RuntimeSkeletonSpawnSystem : ISystem
    {
        private int _spawned;

        public void OnUpdate(ref SystemState state)
        {
            if (!SystemAPI.TryGetSingleton<SkeletonSpawner>(out var spawner) || spawner.Prefab == Entity.Null)
                return;
            if (spawner.SpawnMode != 0)
                return;
            if (_spawned >= spawner.MaxTotal)
                return;

            var em = state.EntityManager;
            SkeletonSpawnHelper.SpawnGrid(ref em, in spawner, ref _spawned);
        }
    }

    /// <summary>
    /// Alternative spawner that runs in SimulationSystemGroup, ordered BEFORE TransformSystemGroup — i.e. the exact
    /// timing recommended for optimized-skeleton spawning (so that ForceInitializeUninitializedOptimizedSkeletonsSystem,
    /// which lives inside TransformSystemGroup, can initialize the skeleton).
    ///
    /// On stock Latios this STILL crashes identically, because the skeleton is not bound (has no DependentSkinnedMesh)
    /// until Kinemation's render sync point in PresentationSystemGroup — which is after TransformSystemGroup. ForceInit
    /// requires DependentSkinnedMesh, so it never matches the freshly-spawned skeleton on the spawn frame, and the
    /// skeleton is bound + skinned that same frame with a still-compressed OptimizedBoneTransform buffer.
    /// Enable via SkeletonSpawnerAuthoring.SpawnMode = 1.
    /// </summary>
    [WorldSystemFilter(WorldSystemFilterFlags.Default)]
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    [UpdateBefore(typeof(TransformSystemGroup))]
    public partial struct EarlySkeletonSpawnSystem : ISystem
    {
        private int _spawned;

        public void OnUpdate(ref SystemState state)
        {
            if (!SystemAPI.TryGetSingleton<SkeletonSpawner>(out var spawner) || spawner.Prefab == Entity.Null)
                return;
            if (spawner.SpawnMode != 1)
                return;
            if (_spawned >= spawner.MaxTotal)
                return;

            var em = state.EntityManager;
            SkeletonSpawnHelper.SpawnGrid(ref em, in spawner, ref _spawned);
        }
    }
}
