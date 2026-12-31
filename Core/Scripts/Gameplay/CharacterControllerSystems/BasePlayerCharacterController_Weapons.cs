using UnityEngine;

namespace MultiplayerARPG
{
    public abstract partial class BasePlayerCharacterController
    {
        /// <summary>
        /// Time for the server to know that the weapons are out, before the action which needs them
        /// </summary>
        protected const float WEAPONS_READY_DELAY = 0.15f;
        /// <summary>
        /// Stop waiting for the character model after this many seconds
        /// </summary>
        protected const float MAX_PREPARE_WEAPONS_DURATION = 3f;

        private bool _isPreparingWeapons;
        private float _weaponsPreparedTime;
        private float _prepareWeaponsTimeoutTime;

        /// <summary>
        /// Characters can't attack or use skills while their weapons are sheathed, so call this before those actions.
        /// It takes the weapons out if they are sheathed, call it again until it returns `TRUE`: the weapons are in the hands,
        /// or they can't be taken out now, then the character will refuse the action.
        /// Override this if something else takes the weapons out.
        /// </summary>
        protected virtual bool PrepareWeapons()
        {
            BasePlayerCharacterEntity entity = PlayingCharacterEntity;
            if (entity.IsWeaponsSheathed)
            {
                _isPreparingWeapons = CanPrepareWeapons();
                if (!_isPreparingWeapons)
                    return true;
                entity.IsWeaponsSheathed = false;
                _weaponsPreparedTime = Time.unscaledTime + WEAPONS_READY_DELAY;
                _prepareWeaponsTimeoutTime = Time.unscaledTime + MAX_PREPARE_WEAPONS_DURATION;
            }
            if (!_isPreparingWeapons)
                return true;
            // The model's state changes when its animation puts the weapons in the hands
            if (entity.CharacterModel != null && entity.CharacterModel.IsWeaponsSheathed && Time.unscaledTime < _prepareWeaponsTimeoutTime)
                _weaponsPreparedTime = Time.unscaledTime + WEAPONS_READY_DELAY;
            _isPreparingWeapons = Time.unscaledTime < _weaponsPreparedTime && !entity.IsDead();
            return !_isPreparingWeapons;
        }

        /// <summary>
        /// Return `FALSE` while the weapons are sheathed for a reason
        /// </summary>
        protected virtual bool CanPrepareWeapons()
        {
            BasePlayerCharacterEntity entity = PlayingCharacterEntity;
            if (entity.IsDead())
                return false;
            if (entity.LadderComponent != null && entity.LadderComponent.ClimbingLadder)
                return false;
            if (entity.MovementState.Has(MovementState.IsUnderWater) && entity.TryGetComponent(out SheathWhileUnderWater _))
                return false;
            if (!entity.PassengingVehicleEntity.IsNull() && entity.PassengingVehicleSeat != null)
                return entity.PassengingVehicleSeat.canAttack || entity.PassengingVehicleSeat.canUseSkill;
            return true;
        }
    }
}
