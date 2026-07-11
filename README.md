# Latios Kinemation — optimized-skeleton skinning crash repro

Minimal reproduction of a hard editor crash (D3D11 device reset) in **Latios Framework 0.15.9**
(`com.latios.latiosframework`) when an **optimized** skeleton is instantiated at runtime and rendered the same
frame it appears.

- **Unity:** 6000.3.19f1
- **Latios Framework:** 0.15.9 (stock, from OpenUPM — see `Packages/manifest.json`)
- **Render pipeline:** URP 17.3.0, D3D11
- **Transforms:** `LATIOS_TRANSFORMS_UNITY` (see `ProjectSettings` scripting defines)
- No Netcode, no Physics, no other gameplay packages. The only project code is in `Assets/Repro/`.

## How to reproduce

1. Open the project (it resolves stock Latios 0.15.9 from OpenUPM).
2. Open `Assets/Repro/Repro.unity`.
3. Enter Play mode.

Within a few seconds the editor **hard-crashes with a D3D11 device reset**
("Failed to present D3D11 swapchain due to device reset/removed").

With the **Jobs Debugger** enabled you instead get the underlying managed exception first:

```
System.IndexOutOfRangeException: Index 22 is out of range of '8' Length.
  at Latios.Kinemation.Systems.SkinningDispatchSystem.WriteBuffersJob.ProcessOptimized (SkinningDispatchSystem.cs:2281)
  at Latios.Kinemation.Systems.SkinningDispatchSystem.WriteBuffersJob.Execute (SkinningDispatchSystem.cs:2006)

System.ArgumentOutOfRangeException: length
  at Latios.Kinemation.Systems.SkinningDispatchSystem.GenerateSkinningCommandsJob.ProcessRequests (SkinningDispatchSystem.cs:1024)
```

Immediately before the crash the console also logs a few of Kinemation's own
`Skeleton Entity(..) does not have enough bones (8 to skin the mesh requiring 52 bones.` messages — these are
**false positives from the very same bug** (the skeleton really has 52 bones; its buffer just has not been expanded
yet, so `length / 6 = 8`). They are not a misconfiguration of this project.

## What the project contains

- `Assets/Repro/Hammer/` — a rigged model (Hammer Warrior) imported with **Optimize Game Objects = ON** (so it bakes
  to an *optimized* skeleton) — from the free "Hammer Warrior Mecanim Animation Pack".
- `Assets/Repro/CharacterDeform.shadergraph` / `.mat` — a URP Lit ShaderGraph with the **Latios Vertex Skinning** node,
  assigned to the model's SkinnedMeshRenderers.
- `Assets/Repro/HammerSkeleton.prefab` — the model + deform material, baked into an entity prefab.
- `Assets/Repro/ReproSubScene.unity` — a SubScene holding `SkeletonSpawnerAuthoring` (references the prefab).
- `Assets/Repro/ReproSpawner.cs` — `RuntimeSkeletonSpawnSystem`: instantiates the prefab from
  `PresentationSystemGroup` (a small bounded burst), so each skeleton is bound + skinned the same frame, before its
  buffer is expanded.
- `Assets/Repro/LatiosBootstrap.cs` — the stock Latios "Unity Transforms — Injection" bootstrap, trimmed to Kinemation.

## Root cause

`KinemationBindingReactiveSystem` runs at **two** sync points so late/runtime-instantiated skeletons are bound before
rendering: the frame sync point (`KinemationFrameSyncPointSuperSystem`, in `LatiosWorldSyncGroup`) and the render sync
point (`KinemationRenderSyncPointSuperSystem`, in `StructuralChangePresentationSystemGroup`).

`InitializeAnimatedBuffersSystem` — which expands an optimized skeleton's compressed `OptimizedBoneTransform` buffer
from `boneCount` to `boneCount * 6` — only runs in `PostSyncPointGroup`, i.e. after the **frame** sync point. The render
sync point has no equivalent initialization pass.

So a skeleton first bound at the render sync point (instantiated in/after simulation, or a Netcode ghost) reaches
`SkinningDispatchSystem` with its buffer still compressed. `ProcessOptimized` computes
`boneCount = bonesFullBuffer.Length / 6` (too small, `53 / 6 = 8`) and over-indexes the bone array on the virtual-mesh
offset path (`bones[offsets[i]]`, `offsets[i] = 22`). The corrupt bone upload becomes a malformed GPU dispatch → device
reset.

## Fix

Run `InitializeAnimatedBuffersSystem` after `KinemationBindingReactiveSystem` at the render sync point too, mirroring the
frame sync point, so any skeleton bound there is expanded before it is skinned. One line in
`Kinemation/Systems/KinemationSuperSystems.cs` → `KinemationRenderSyncPointSuperSystem.CreateSystems()`:

```csharp
GetOrCreateAndAddUnmanagedSystem<InitializeAnimatedBuffersSystem>();
```

With that change this repro spawns and renders all skeletons with **no errors and no crash**.
