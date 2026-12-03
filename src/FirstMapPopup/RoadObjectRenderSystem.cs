// Render filtering adapted from NoSpeedLimitMarkings (MIT).
// See THIRD-PARTY-NOTICES.txt for attribution and license.
using Game;
using Game.Common;
using Game.Rendering;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;

namespace FirstMapPopup
{
    public partial class RoadObjectRenderSystem : GameSystemBase
    {
        private PreCullingSystem _preCulling;
        private RoadObjectTrackingSystem _tracking;

        [BurstCompile]
        private struct FilterObjectsJob : IJobParallelForDefer
        {
            public NativeArray<PreCullingData> Data;
            [ReadOnly] public NativeParallelHashSet<Entity>.ReadOnly Hidden;
            [ReadOnly] public EntityStorageInfoLookup Entities;
            [ReadOnly] public ComponentLookup<Deleted> Deleted;

            public void Execute(int index)
            {
                var item = Data[index];
                if ((item.m_Flags & PreCullingFlags.NearCamera) == 0 || !Hidden.Contains(item.m_Entity)
                    || !Entities.Exists(item.m_Entity) || Deleted.HasComponent(item.m_Entity)) return;

                item.m_Flags &= ~PreCullingFlags.NearCamera;
                Data[index] = item;
            }
        }

        protected override void OnCreate()
        {
            base.OnCreate();
            _preCulling = World.GetOrCreateSystemManaged<PreCullingSystem>();
            _tracking = World.GetOrCreateSystemManaged<RoadObjectTrackingSystem>();
        }

        protected override void OnUpdate()
        {
            if (Mod.Settings == null || !_tracking.HasHiddenObjects) return;
            var data = _preCulling.GetUpdatedData(false, out JobHandle dependencies);
            var filter = new FilterObjectsJob
            {
                Data = data.AsDeferredJobArray(),
                Hidden = _tracking.HiddenObjects,
                Entities = GetEntityStorageInfoLookup(),
                Deleted = GetComponentLookup<Deleted>(true)
            }.Schedule(data, 64, JobHandle.CombineDependencies(Dependency, dependencies));
            _preCulling.AddCullingDataWriter(filter);
            _tracking.AddVisibilityReader(filter);
            Dependency = filter;
        }
    }
}
