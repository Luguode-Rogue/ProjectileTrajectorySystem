using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using System;
using System.Collections;
using System.Reflection;

namespace ProjectileTrajectorySystem
{
    public class NavalDLCmBehavior : MissionLogic
    {
        public override void OnMissionTick(float dt)
        {
            if (ProjectileTrajectorySettingsManager.Settings.EnableTrajectory &&
                ProjectileTrajectorySettingsManager.Settings.PlayerTrajectory &&
                (ProjectileTrajectorySettingsManager.Settings.RenderGameEntities ||
                 ProjectileTrajectorySettingsManager.Settings.RenderLines))
            {
                NavalDLCTrajectorySupport.UpdatePlayerShipTrajectory();
            }
        }
    }

    public static class NavalDLCTrajectorySupport
    {
        private static bool _initialized;
        private static bool _navalAvailable;

        private static Type _agentNavalComponentType;
        private static PropertyInfo _steppedShipProperty;
        private static PropertyInfo _shipSiegeWeaponProperty;
        private static FieldInfo _agentComponentsField;

        private static void Init()
        {
            if (_initialized)
                return;

            _initialized = true;

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var type = asm.GetType("NavalDLC.Missions.AgentNavalComponent");
                if (type != null)
                {
                    _agentNavalComponentType = type;

                    var missionShipType =
                        asm.GetType("NavalDLC.Missions.Objects.MissionShip");

                    _steppedShipProperty =
                        _agentNavalComponentType.GetProperty("SteppedShip",
                            BindingFlags.Instance | BindingFlags.Public);

                    _shipSiegeWeaponProperty =
                        missionShipType?.GetProperty("ShipSiegeWeapon",
                            BindingFlags.Instance | BindingFlags.Public);

                    _agentComponentsField =
                        typeof(Agent).GetField("_components",
                            BindingFlags.Instance | BindingFlags.NonPublic);

                    _navalAvailable =
                        _steppedShipProperty != null &&
                        _shipSiegeWeaponProperty != null &&
                        _agentComponentsField != null;
                    return;
                }
            }

            _navalAvailable = false;
        }
        public static void UpdatePlayerShipTrajectory()
        {
            var settings = ProjectileTrajectorySettingsManager.Settings;
            if (!settings.EnableTrajectory || !settings.PlayerTrajectory || !settings.PlayerNavalTrajectory) return;
            Agent player = Agent.Main;
            if (TryGetPlayerShipWeapon(player, out var weapon))
                PlayerTrajectorySystem.UpdateShipWeapon(player, weapon);
        }

        internal static bool TryGetPlayerShipWeapon(Agent player, out RangedSiegeWeapon weapon)
        {
            weapon = null;
            Init();
            if (!_navalAvailable || player == null || !player.IsActive()) return false;
            object component = GetNavalComponent(player);
            if (component == null) return false;
            object ship = _steppedShipProperty.GetValue(component);
            if (ship == null) return false;
            weapon = _shipSiegeWeaponProperty.GetValue(ship) as RangedSiegeWeapon;
            return weapon != null;
        }
        private static object GetNavalComponent(Agent agent)
        {
            var list = _agentComponentsField.GetValue(agent) as IEnumerable;
            if (list == null)
                return null;

            foreach (var comp in list)
            {
                if (comp == null)
                    continue;

                if (comp.GetType() == _agentNavalComponentType)
                    return comp;
            }

            return null;
        }
    }
}
