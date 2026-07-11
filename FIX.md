# The fix (no-crash branch)

This branch is identical to the `crash` branch except that it uses a **patched** Latios Framework
(embedded under `Packages/com.latios.latiosframework/`) instead of stock 0.15.9 from OpenUPM. Enter Play here and the
same runtime-spawned optimized skeletons bind, expand, and render with **no errors and no crash**.

The patch is a single line, in
`Packages/com.latios.latiosframework/Kinemation/Systems/KinemationSuperSystems.cs`,
inside `KinemationRenderSyncPointSuperSystem.CreateSystems()`:

```diff
             GetOrCreateAndAddUnmanagedSystem<LatiosUpdateEntitiesGraphicsChunkStructureSystem>();
             GetOrCreateAndAddUnmanagedSystem<LatiosAddWorldAndChunkRenderBoundsSystem>();
             GetOrCreateAndAddUnmanagedSystem<KinemationBindingReactiveSystem>();
+            // Expand the buffers of optimized skeletons first bound here (e.g. runtime-instantiated or netcode ghosts)
+            // before they are skinned; the frame sync point is followed by this system in PostSyncPointGroup, this one was not.
+            GetOrCreateAndAddUnmanagedSystem<InitializeAnimatedBuffersSystem>();
```

`InitializeAnimatedBuffersSystem` (which expands an optimized skeleton's compressed `OptimizedBoneTransform` buffer from
`boneCount` to `boneCount * 6`) already runs after the **frame** sync point, in `PostSyncPointGroup`. The **render** sync
point (`KinemationRenderSyncPointSuperSystem`) binds late/runtime-instantiated skeletons too, but had no equivalent
initialization pass — so those skeletons reached the skinning dispatch still compressed. Running the same system after the
render-sync binding closes the gap.

See the upstream PR for the full analysis. (The embedded copy excludes the `Calligraphics` module's native text-shaping
libraries to keep the branch small; nothing in this repro uses it.)
