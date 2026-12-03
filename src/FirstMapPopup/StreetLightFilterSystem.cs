using Game;
using Game.Buildings;
using Game.Common;
using Game.Effects;
using Game.SceneFlow;
using Game.Tools;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;

namespace FirstMapPopup
{
    // The culling job copies visible lights into a separate output before we restore the input.
    public partial class StreetLightFilterSystem : GameSystemBase
    {
        private EffectControlSystem _effects;
        private RoadObjectTrackingSystem _tracking;
        private NativeList<OriginalLight> _originals;
        private JobHandle _lastEffectJob;
        private bool _needsRestore;

        private struct OriginalLight
        {
            public int Index;
            public Entity Owner, Prefab;
            public int EffectIndex;
            public float Intensity;
        }

        [BurstCompile]
        private struct FilterLightsJob : IJob
        {
            public NativeList<EnabledEffectData> Data;
            public NativeList<OriginalLight> Originals;
            [ReadOnly] public NativeParallelHashSet<Entity>.ReadOnly Hidden;
            [ReadOnly] public EntityStorageInfoLookup Entities;
            [ReadOnly] public ComponentLookup<Owner> Owners;
            [ReadOnly] public ComponentLookup<Deleted> Deleted;
            [ReadOnly] public ComponentLookup<Temp> Temporary;
            [ReadOnly] public ComponentLookup<Building> Buildings;

            public void Execute()
            {
                const EnabledEffectFlags light = EnabledEffectFlags.IsLight | EnabledEffectFlags.IsEnabled;
                for (int i = 0; i < Data.Length; i++)
                {
                    var item = Data[i];
                    if ((item.m_Flags & light) != light || item.m_Intensity == 0f || !IsHiddenSource(item.m_Owner))
                        continue;

                    Originals.Add(new OriginalLight { Index = i, Owner = item.m_Owner,
                        Prefab = item.m_Prefab, EffectIndex = item.m_EffectIndex, Intensity = item.m_Intensity });
                    item.m_Intensity = 0f;
                    Data[i] = item;
                }
            }

            private bool IsHiddenSource(Entity owner)
            {
                for (int depth = 0; depth < 32 && Entities.Exists(owner); depth++)
                {
                    if (Deleted.HasComponent(owner) || Temporary.HasComponent(owner) || Buildings.HasComponent(owner))
                        return false;
                    if (Hidden.Contains(owner)) return true;
                    if (!Owners.TryGetComponent(owner, out var ownership) || ownership.m_Owner == owner) return false;
                    owner = ownership.m_Owner;
                }
                return false;
            }
        }

        [BurstCompile]
        private struct RestoreLightsJob : IJob
        {
            public NativeList<EnabledEffectData> Data;
            public NativeList<OriginalLight> Originals;

            public void Execute()
            {
                foreach (var original in Originals)
                {
                    if (original.Index >= Data.Length) continue;
                    var item = Data[original.Index];
                    // An effect slot may have been recycled or changed by another system.
                    if (item.m_Owner != original.Owner || item.m_Prefab != original.Prefab
                        || item.m_EffectIndex != original.EffectIndex || item.m_Intensity != 0f) continue;

                    item.m_Intensity = original.Intensity;
                    Data[original.Index] = item;
                }
                Originals.Clear();
            }
        }

        protected override void OnCreate()
        {
            base.OnCreate();
            _effects = World.GetOrCreateSystemManaged<EffectControlSystem>();
            _tracking = World.GetOrCreateSystemManaged<RoadObjectTrackingSystem>();
            _originals = new NativeList<OriginalLight>(64, Allocator.Persistent);
        }

        protected override void OnUpdate()
        {
            // Recover if the paired restore system was skipped on the preceding update.
            ScheduleRestore();
            if (Mod.Settings == null || GameManager.instance == null
                || GameManager.instance.gameMode != GameMode.Game || !_tracking.HasHiddenStreetLights) return;

            var data = _effects.GetEnabledData(false, out JobHandle dependencies);
            var filter = new FilterLightsJob
            {
                Data = data,
                Originals = _originals,
                Hidden = _tracking.HiddenStreetLights,
                Entities = GetEntityStorageInfoLookup(),
                Owners = GetComponentLookup<Owner>(true),
                Deleted = GetComponentLookup<Deleted>(true),
                Temporary = GetComponentLookup<Temp>(true),
                Buildings = GetComponentLookup<Building>(true)
            }.Schedule(JobHandle.CombineDependencies(Dependency, dependencies, _lastEffectJob));

            _effects.AddEnabledDataWriter(filter);
            _tracking.AddVisibilityReader(filter);
            Dependency = filter;
            _lastEffectJob = filter;
            _needsRestore = true;
        }

        internal void ScheduleRestore()
        {
            if (!_needsRestore) return;

            var data = _effects.GetEnabledData(false, out JobHandle dependencies);
            _lastEffectJob = new RestoreLightsJob
            {
                Data = data,
                Originals = _originals
            }.Schedule(JobHandle.CombineDependencies(dependencies, _lastEffectJob));
            _effects.AddEnabledDataWriter(_lastEffectJob);
            _needsRestore = false;
        }

        internal void FinishRestore()
        {
            ScheduleRestore();
            _lastEffectJob.Complete();
        }

        protected override void OnDestroy()
        {
            _lastEffectJob.Complete();
            _originals.Dispose();
            base.OnDestroy();
        }
    }

    public partial class StreetLightRestoreSystem : GameSystemBase
    {
        private StreetLightFilterSystem _filter;

        protected override void OnCreate()
        {
            base.OnCreate();
            _filter = World.GetOrCreateSystemManaged<StreetLightFilterSystem>();
        }

        protected override void OnUpdate() => _filter.ScheduleRestore();
    }
}
