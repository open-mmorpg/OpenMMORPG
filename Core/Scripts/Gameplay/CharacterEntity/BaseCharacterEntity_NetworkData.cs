using Insthync.UnityEditorUtils;
using LiteNetLibManager;
using System.Collections.Generic;
using UnityEngine;

namespace MultiplayerARPG
{
    public partial class BaseCharacterEntity
    {
        #region Sync data
        [Category("Sync Fields")]
        [SerializeField]
        protected SyncFieldString id = new SyncFieldString();
        [SerializeField]
        protected SyncFieldInt metaDataId = new SyncFieldInt();
        [SerializeField]
        protected SyncFieldInt level = new SyncFieldInt();
        [SerializeField]
        protected SyncFieldInt exp = new SyncFieldInt();
        [SerializeField]
        protected SyncFieldInt currentMp = new SyncFieldInt();
        [SerializeField]
        protected SyncFieldInt currentStamina = new SyncFieldInt();
        [SerializeField]
        protected SyncFieldInt currentFood = new SyncFieldInt();
        [SerializeField]
        protected SyncFieldInt currentWater = new SyncFieldInt();
        [SerializeField]
        protected SyncFieldByte equipWeaponSet = new SyncFieldByte();
        [SerializeField]
        protected SyncFieldBool isWeaponsSheathed = new SyncFieldBool();
        [SerializeField]
        protected SyncFieldUShort pitch = new SyncFieldUShort();
        [SerializeField]
        protected SyncFieldVector3 lookPosition = new SyncFieldVector3();
        [SerializeField]
        protected SyncFieldAimPosition aimPosition = new SyncFieldAimPosition();
        [SerializeField]
        protected SyncFieldUInt targetEntityId = new SyncFieldUInt();
        [SerializeField]
        protected SyncFieldCharacterMount mount = new SyncFieldCharacterMount();
        [SerializeField]
        protected SyncFieldCharacterSummoner summoner = new SyncFieldCharacterSummoner();

        [Category(101, "Sync Lists", false)]
        [SerializeField]
        protected SyncListEquipWeapons selectableWeaponSets = new SyncListEquipWeapons();
        [SerializeField]
        protected SyncListCharacterAttribute attributes = new SyncListCharacterAttribute();
        [SerializeField]
        protected SyncListCharacterSkill skills = new SyncListCharacterSkill();
        [SerializeField]
        protected SyncListCharacterSkillUsage skillUsages = new SyncListCharacterSkillUsage();
        [SerializeField]
        protected SyncListCharacterBuff buffs = new SyncListCharacterBuff();
        [SerializeField]
        protected SyncListCharacterItem equipItems = new SyncListCharacterItem();
        [SerializeField]
        protected SyncListCharacterItem nonEquipItems = new SyncListCharacterItem();
        [SerializeField]
        protected SyncListCharacterSummon summons = new SyncListCharacterSummon();
        #endregion

        #region Fields/Interface implementation
        public string Id { get { return id.Value; } set { id.Value = value; } }
        private int _localMetaDataId;
        public int MetaDataId
        {
            get
            {
                if (metaDataId.Value != 0)
                    return metaDataId.Value;
                return _localMetaDataId;
            }
            set
            {
                if (CurrentGameManager.IsServer)
                    metaDataId.Value = value;
                _localMetaDataId = value;
            }
        }
        public string CharacterName { get { return syncTitle.Value; } set { syncTitle.Value = value; } }
        public int Level { get { return level.Value; } set { level.Value = value; } }
        public int Exp { get { return exp.Value; } set { exp.Value = value; } }
        public int CurrentMp { get { return currentMp.Value; } set { currentMp.Value = value; } }
        public int CurrentStamina { get { return currentStamina.Value; } set { currentStamina.Value = value; } }
        public int CurrentFood { get { return currentFood.Value; } set { currentFood.Value = value; } }
        public int CurrentWater { get { return currentWater.Value; } set { currentWater.Value = value; } }
        public virtual int IconDataId { get; set; }
        public virtual int FrameDataId { get; set; }
        public virtual int BackgroundDataId { get; set; }
        public virtual int TitleDataId { get; set; }
        public virtual int FactionId { get; set; }
        public virtual int Reputation { get; set; }
        public byte EquipWeaponSet
        {
            get { return equipWeaponSet.Value; }
            set { equipWeaponSet.Value = value; }
        }
        public bool IsWeaponsSheathed
        {
            get { return isWeaponsSheathed.Value; }
            set { isWeaponsSheathed.Value = value; }
        }
        public EquipWeapons EquipWeapons
        {
            get
            {
                if (EquipWeaponSet < SelectableWeaponSets.Count)
                    return SelectableWeaponSets[EquipWeaponSet];
                return new EquipWeapons();
            }
            set
            {
                this.FillWeaponSetsIfNeeded(EquipWeaponSet);
                SelectableWeaponSets[EquipWeaponSet] = value;
            }
        }
        // 10000 pitch units per 360 degrees, so 14 is about 0.5 degrees
        public const int PITCH_SYNC_DEADBAND = 14;
        // tan(0.25 degrees) squared
        public const float LOOK_SYNC_DEADBAND_TAN_SQR = 0.00436f * 0.00436f;
        // A look change inside the deadband still goes out once none was sent for this long, so the server gets the settled aim
        public const float LOOK_SYNC_SETTLE_DURATION = 0.25f;
        // The server passes a character's aim and look position on to other clients at most once in this many
        // seconds. The server itself has every change, and an attack or a skill sends its aim with its trigger
        // (SimulateActionTriggerData), so only what another client shows of them between attacks is this coarse
        public const float AIM_AND_LOOK_RELAY_INTERVAL = 0.2f;
        private RelayedVector3Smoother _smoothedLookPosition;
        private RelayedAimPositionSmoother _smoothedAimPosition;
        private float _lookSyncTime;

        public float Pitch
        {
            get
            {
                return (float)pitch.Value * 0.0001f * 360f;
            }
            set
            {
                ushort newPitch = (ushort)(value / 360f * 10000);
                // Pitch only drives IK: changes under ~0.5 degrees are not worth sending every tick
                if (Mathf.Abs(newPitch - pitch.Value) < PITCH_SYNC_DEADBAND)
                    return;
                pitch.Value = newPitch;
            }
        }
        public Vector3 LookPosition
        {
            get
            {
                return lookPosition.Value;
            }
            set
            {
                // Skip changes under ~0.25 degrees seen from the character, so a still camera stops sending.
                // Not a rate cap: the server reads this for missile aim (e.g. MissileOriginAligner).
                Vector3 oldValue = lookPosition.Value;
                if (oldValue != Vector3.zero &&
                    (value - oldValue).sqrMagnitude <= (value - EntityTransform.position).sqrMagnitude * LOOK_SYNC_DEADBAND_TAN_SQR &&
                    Time.unscaledTime - _lookSyncTime < LOOK_SYNC_SETTLE_DURATION)
                    return;
                _lookSyncTime = Time.unscaledTime;
                lookPosition.Value = value;
            }
        }
        public AimPosition AimPosition
        {
            get
            {
                return aimPosition.Value;
            }
            set
            {
                aimPosition.Value = value;
            }
        }
        /// <summary>
        /// <see cref="LookPosition"/> to show on a client for a character which is not its own. That client gets
        /// a new look position a few times a second (<see cref="AIM_AND_LOOK_RELAY_INTERVAL"/>): this one moves
        /// from each to the next and does not jump, and is up to that interval behind. On the server and on the
        /// client which owns the character it is the look position itself
        /// </summary>
        public Vector3 SmoothedLookPosition
        {
            get
            {
                if (IsServer || IsOwnerClient)
                    return lookPosition.Value;
                return _smoothedLookPosition.GetValue(Time.unscaledTime);
            }
        }
        /// <summary>
        /// <see cref="AimPosition"/> to show on a client for a character which is not its own, in the way of
        /// <see cref="SmoothedLookPosition"/>. An attack or a skill does not use it: its trigger has the aim
        /// </summary>
        public AimPosition SmoothedAimPosition
        {
            get
            {
                if (IsServer || IsOwnerClient)
                    return aimPosition.Value;
                return _smoothedAimPosition.GetValue(Time.unscaledTime);
            }
        }

        public CharacterMount Mount
        {
            get
            {
                return mount.Value;
            }
            set
            {
                mount.Value = value;
            }
        }

        public CharacterSummoner Summoner
        {
            get { return summoner.Value; }
            set { summoner.Value = value; }
        }

        private BaseCharacterEntity _summonerEntity;
        public BaseCharacterEntity SummonerEntity
        {
            get
            {
                if (IsSummoned && _summonerEntity == null)
                {
                    LiteNetLibIdentity identity;
                    if (Manager.Assets.TryGetSpawnedObject(Summoner.objectId, out identity))
                        _summonerEntity = identity.GetComponent<BaseCharacterEntity>();
                }
                return _summonerEntity;
            }
            protected set
            {
                _summonerEntity = value;
                if (IsServer)
                {
                    Summoner = new CharacterSummoner()
                    {
                        type = Summoner.type,
                        objectId = _summonerEntity != null ? _summonerEntity.ObjectId : 0,
                    };
                }
            }
        }

        public SummonType SummonType
        {
            get { return Summoner.type; }
            protected set
            {
                if (IsServer)
                {
                    Summoner = new CharacterSummoner()
                    {
                        type = value,
                        objectId = Summoner.objectId,
                    };
                }
            }
        }

        public bool IsSummoned
        {
            get { return SummonType != SummonType.None; }
        }

        public bool IsSummonedAndSummonerExisted
        {
            get { return IsSummoned && SummonerEntity != null; }
        }

        public IList<EquipWeapons> SelectableWeaponSets
        {
            get { return selectableWeaponSets; }
            set
            {
                selectableWeaponSets.Clear();
                selectableWeaponSets.AddRange(value);
            }
        }

        public IList<CharacterAttribute> Attributes
        {
            get { return attributes; }
            set
            {
                attributes.Clear();
                attributes.AddRange(value);
            }
        }

        public IList<CharacterSkill> Skills
        {
            get { return skills; }
            set
            {
                skills.Clear();
                skills.AddRange(value);
            }
        }

        public IList<CharacterSkillUsage> SkillUsages
        {
            get { return skillUsages; }
            set
            {
                skillUsages.Clear();
                skillUsages.AddRange(value);
            }
        }

        public IList<CharacterBuff> Buffs
        {
            get { return buffs; }
            set
            {
                buffs.Clear();
                buffs.AddRange(value);
            }
        }

        public IList<CharacterItem> EquipItems
        {
            get { return equipItems; }
            set
            {
                // Validate items
                HashSet<string> equipPositions = new HashSet<string>();
                IArmorItem tempArmor;
                string tempEquipPosition;
                for (int i = value.Count - 1; i >= 0; --i)
                {
                    // Remove empty slot
                    if (value[i].IsEmptySlot())
                    {
                        value.RemoveAt(i);
                        continue;
                    }
                    // Remove non-armor item
                    tempArmor = value[i].GetArmorItem();
                    if (tempArmor == null)
                    {
                        value.RemoveAt(i);
                        continue;
                    }
                    tempEquipPosition = GetEquipPosition(tempArmor.GetEquipPosition(), value[i].equipSlotIndex);
                    if (equipPositions.Contains(tempEquipPosition))
                    {
                        value.RemoveAt(i);
                        continue;
                    }
                    equipPositions.Add(tempEquipPosition);
                }
                equipItems.Clear();
                equipItems.AddRange(value);
            }
        }

        public IList<CharacterItem> NonEquipItems
        {
            get { return nonEquipItems; }
            set
            {
                nonEquipItems.Clear();
                nonEquipItems.AddRange(value);
            }
        }

        public IList<CharacterSummon> Summons
        {
            get { return summons; }
            set
            {
                summons.Clear();
                summons.AddRange(value);
            }
        }
        #endregion

        #region Network setup functions
        protected override void SetupNetElements()
        {
            base.SetupNetElements();
            // Sync fields
            id.syncMode = LiteNetLibSyncFieldMode.ServerToClients;
            id.redundancyCount = 0;
            metaDataId.syncMode = LiteNetLibSyncFieldMode.ServerToClients;
            metaDataId.redundancyCount = 0;
            level.syncMode = LiteNetLibSyncFieldMode.ServerToClients;
            exp.syncMode = LiteNetLibSyncFieldMode.ServerToClients;
            isInvincible.syncMode = LiteNetLibSyncFieldMode.ServerToClients;
            currentHp.syncMode = LiteNetLibSyncFieldMode.ServerToClients;
            currentMp.syncMode = LiteNetLibSyncFieldMode.ServerToClients;
            currentStamina.syncMode = LiteNetLibSyncFieldMode.ServerToClients;
            currentFood.syncMode = LiteNetLibSyncFieldMode.ServerToClients;
            currentWater.syncMode = LiteNetLibSyncFieldMode.ServerToClients;
            equipWeaponSet.syncMode = LiteNetLibSyncFieldMode.ServerToClients;
            isWeaponsSheathed.syncMode = LiteNetLibSyncFieldMode.ClientMulticast;
            pitch.syncMode = LiteNetLibSyncFieldMode.ServerToClients;
            aimPosition.syncMode = LiteNetLibSyncFieldMode.ClientMulticast;
            aimPosition.serverSendInterval = AIM_AND_LOOK_RELAY_INTERVAL;
            targetEntityId.syncMode = LiteNetLibSyncFieldMode.ServerToClients;
            mount.syncMode = LiteNetLibSyncFieldMode.ServerToOwnerClient;
            summoner.syncMode = LiteNetLibSyncFieldMode.ServerToClients;
            // Sync lists
            selectableWeaponSets.forOwnerOnly = false;
            attributes.forOwnerOnly = false;
            skills.forOwnerOnly = false;
            skillUsages.forOwnerOnly = true;
            buffs.forOwnerOnly = false;
            equipItems.forOwnerOnly = false;
            nonEquipItems.forOwnerOnly = true;
            summons.forOwnerOnly = true;

            // On data changed events
            id.onChange += OnIdChange;
            syncTitle.onChange += OnCharacterNameChange;
            metaDataId.onChange += OnMetaDataIdChange;
            level.onChange += OnLevelChange;
            exp.onChange += OnExpChange;
            isInvincible.onChange += OnIsInvincibleChange;
            currentMp.onChange += OnCurrentMpChange;
            currentStamina.onChange += OnCurrentStaminaChange;
            currentFood.onChange += OnCurrentFoodChange;
            currentWater.onChange += OnCurrentWaterChange;
            equipWeaponSet.onChange += OnEquipWeaponSetChange;
            isWeaponsSheathed.onChange += OnIsWeaponsSheathedChange;
            pitch.onChange += OnPitchChange;
            lookPosition.onChange += OnLookPositionChange;
            aimPosition.onChange += OnAimPositionChange;
            targetEntityId.onChange += OnTargetEntityIdChange;
            mount.onChange += OnMountChange;
            summoner.onChange += OnSummonerChange;
            // On list changed events
            selectableWeaponSets.onOperation += OnSelectableWeaponSetsOperation;
            attributes.onOperation += OnAttributesOperation;
            skills.onOperation += OnSkillsOperation;
            skillUsages.onOperation += OnSkillUsagesOperation;
            buffs.onOperation += OnBuffsOperation;
            equipItems.onOperation += OnEquipItemsOperation;
            nonEquipItems.onOperation += OnNonEquipItemsOperation;
            summons.onOperation += OnSummonsOperation;
        }

        protected override void EntityOnDestroy()
        {
            base.EntityOnDestroy();
            // On data changed events
            id.onChange -= OnIdChange;
            syncTitle.onChange -= OnCharacterNameChange;
            metaDataId.onChange -= OnMetaDataIdChange;
            level.onChange -= OnLevelChange;
            exp.onChange -= OnExpChange;
            isInvincible.onChange -= OnIsInvincibleChange;
            currentMp.onChange -= OnCurrentMpChange;
            currentStamina.onChange -= OnCurrentStaminaChange;
            currentFood.onChange -= OnCurrentFoodChange;
            currentWater.onChange -= OnCurrentWaterChange;
            equipWeaponSet.onChange -= OnEquipWeaponSetChange;
            isWeaponsSheathed.onChange -= OnIsWeaponsSheathedChange;
            pitch.onChange -= OnPitchChange;
            lookPosition.onChange -= OnLookPositionChange;
            aimPosition.onChange -= OnAimPositionChange;
            targetEntityId.onChange -= OnTargetEntityIdChange;
            mount.onChange -= OnMountChange;
            summoner.onChange -= OnSummonerChange;
            // On list changed events
            selectableWeaponSets.onOperation -= OnSelectableWeaponSetsOperation;
            attributes.onOperation -= OnAttributesOperation;
            skills.onOperation -= OnSkillsOperation;
            skillUsages.onOperation -= OnSkillUsagesOperation;
            buffs.onOperation -= OnBuffsOperation;
            equipItems.onOperation -= OnEquipItemsOperation;
            nonEquipItems.onOperation -= OnNonEquipItemsOperation;
            summons.onOperation -= OnSummonsOperation;

            if (UICharacterEntity != null)
                Destroy(UICharacterEntity.gameObject);
        }
        #endregion

        #region Sync data changed callback
        private void OnIdChange(bool isInitial, string oldId, string id)
        {
            if (onIdChange != null)
                onIdChange.Invoke(this, oldId, id);
        }

        private void OnCharacterNameChange(bool isInitial, string oldCharacterName, string characterName)
        {
            if (onCharacterNameChange != null)
                onCharacterNameChange.Invoke(this, oldCharacterName, characterName);
        }

        private void OnMetaDataIdChange(bool isInitial, int oldMetaDataId, int metaDataId)
        {
            _localMetaDataId = metaDataId;
            IsRecaching = true;
            if (onMetaDataIdChange != null)
                onMetaDataIdChange.Invoke(this, oldMetaDataId, metaDataId);
        }

        private void OnLevelChange(bool isInitial, int oldLevel, int level)
        {
            IsRecaching = true;
            if (onLevelChange != null)
                onLevelChange.Invoke(this, oldLevel, level);
        }

        private void OnExpChange(bool isInitial, int oldExp, int exp)
        {
            if (onExpChange != null)
                onExpChange.Invoke(this, oldExp, exp);
        }

        private void OnIsInvincibleChange(bool isInitial, bool oldIsInvincible, bool isInvincible)
        {
            if (onIsInvincibleChange != null)
                onIsInvincibleChange.Invoke(this, oldIsInvincible, isInvincible);
        }

        private void OnCurrentMpChange(bool isInitial, int oldCurrentMp, int currentMp)
        {
            if (onCurrentMpChange != null)
                onCurrentMpChange.Invoke(this, oldCurrentMp, currentMp);
        }

        private void OnCurrentStaminaChange(bool isInitial, int oldCurrentStamina, int currentStamina)
        {
            if (onCurrentStaminaChange != null)
                onCurrentStaminaChange.Invoke(this, oldCurrentStamina, currentStamina);
        }

        private void OnCurrentFoodChange(bool isInitial, int oldCurrentFood, int currentFood)
        {
            if (onCurrentFoodChange != null)
                onCurrentFoodChange.Invoke(this, oldCurrentFood, currentFood);
        }

        private void OnCurrentWaterChange(bool isInitial, int oldCurrentWater, int currentWater)
        {
            if (onCurrentWaterChange != null)
                onCurrentWaterChange.Invoke(this, oldCurrentWater, currentWater);
        }

        protected virtual void OnEquipWeaponSetChange(bool isInitial, byte oldEquipWeaponSet, byte equipWeaponSet)
        {
            MarkToUpdateAppearances();
            MarkToUpdateAmmoSim();
            IsRecaching = true;
            if (onEquipWeaponSetChange != null)
                onEquipWeaponSetChange.Invoke(this, oldEquipWeaponSet, equipWeaponSet);
        }

        protected virtual void OnIsWeaponsSheathedChange(bool isInitial, bool oldIsWeaponsSheathed, bool isWeaponsSheathed)
        {
            MarkToUpdateAppearances();
            IsRecaching = true;
            if (onIsWeaponsSheathedChange != null)
                onIsWeaponsSheathedChange.Invoke(this, oldIsWeaponsSheathed, isWeaponsSheathed);
        }

        private void OnPitchChange(bool isInitial, ushort oldPitch, ushort pitch)
        {
            if (onPitchChange != null)
                onPitchChange.Invoke(this, oldPitch, pitch);
        }

        private void OnLookPositionChange(bool isInitial, Vector3 oldLookPosition, Vector3 lookPosition)
        {
            if (!IsServer && !IsOwnerClient)
            {
                // The first one has nowhere to come from: a look position which was never set is zero
                if (isInitial || oldLookPosition == Vector3.zero)
                    _smoothedLookPosition.SnapTo(lookPosition);
                else
                    _smoothedLookPosition.MoveTo(lookPosition, Time.unscaledTime, AIM_AND_LOOK_RELAY_INTERVAL);
            }
            if (onLookPositionChange != null)
                onLookPositionChange.Invoke(this, oldLookPosition, lookPosition);
        }

        private void OnAimPositionChange(bool isInitial, AimPosition oldAimPosition, AimPosition aimPosition)
        {
            if (!IsServer && !IsOwnerClient)
            {
                if (isInitial)
                    _smoothedAimPosition.SnapTo(aimPosition);
                else
                    _smoothedAimPosition.MoveTo(aimPosition, Time.unscaledTime, AIM_AND_LOOK_RELAY_INTERVAL);
            }
            if (onAimPositionChange != null)
                onAimPositionChange.Invoke(this, oldAimPosition, aimPosition);
        }

        private void OnTargetEntityIdChange(bool isInitial, uint oldTargetEntityId, uint targetEntityId)
        {
            if (onTargetEntityIdChange != null)
                onTargetEntityIdChange.Invoke(this, oldTargetEntityId, targetEntityId);
        }

        private void OnMountChange(bool isInitial, CharacterMount oldMount, CharacterMount mount)
        {
            // Only recache when mount type/source/level changes (not timer/HP updates)
            if (oldMount.type != mount.type || oldMount.sourceId != mount.sourceId || oldMount.level != mount.level)
                IsRecaching = true;
            if (onMountChange != null)
                onMountChange.Invoke(this, oldMount, mount);
        }

        private void OnSummonerChange(bool isInitial, CharacterSummoner oldSummoner, CharacterSummoner mount)
        {
            // Only recache when mount type/source/level changes (not timer/HP updates)
            if (oldSummoner.type != mount.type || oldSummoner.objectId != mount.objectId)
                IsRecaching = true;
            if (onSummonerChange != null)
                onSummonerChange.Invoke(this, oldSummoner, mount);
        }
        #endregion

        #region Net functions operation callback
        private void OnSelectableWeaponSetsOperation(LiteNetLibSyncListOp operation, int index, EquipWeapons oldItem, EquipWeapons newItem)
        {
            switch (operation)
            {
                case LiteNetLibSyncListOp.Set:
                case LiteNetLibSyncListOp.Dirty:
                    if (oldItem.IsDiffer(newItem, out _, out _, true, true, true, true))
                    {
                        MarkToUpdateAppearances();
                        MarkToUpdateAmmoSim();
                        IsRecaching = true;
                    }
                    else if (oldItem.rightHand.ammo != newItem.rightHand.ammo ||
                        oldItem.leftHand.ammo != newItem.leftHand.ammo)
                    {
                        MarkToUpdateAmmoSim();
                        IsRecaching = true;
                    }
                    else if (!Mathf.Approximately(oldItem.rightHand.durability, newItem.rightHand.durability) ||
                        !Mathf.Approximately(oldItem.leftHand.durability, newItem.leftHand.durability))
                    {
                        IsRecaching = true;
                    }
                    break;
                default:
                    MarkToUpdateAppearances();
                    MarkToUpdateAmmoSim();
                    IsRecaching = true;
                    break;
            }
            if (onSelectableWeaponSetsOperation != null)
                onSelectableWeaponSetsOperation.Invoke(operation, index, oldItem, newItem);
        }

        private void OnAttributesOperation(LiteNetLibSyncListOp operation, int index, CharacterAttribute oldItem, CharacterAttribute newItem)
        {
            switch (operation)
            {
                case LiteNetLibSyncListOp.Set:
                case LiteNetLibSyncListOp.Dirty:
                    if (oldItem.dataId != newItem.dataId ||
                        oldItem.amount != newItem.amount)
                        IsRecaching = true;
                    break;
                default:
                    IsRecaching = true;
                    break;
            }
            if (onAttributesOperation != null)
                onAttributesOperation.Invoke(operation, index, oldItem, newItem);
        }

        private void OnSkillsOperation(LiteNetLibSyncListOp operation, int index, CharacterSkill oldItem, CharacterSkill newItem)
        {
            switch (operation)
            {
                case LiteNetLibSyncListOp.Set:
                case LiteNetLibSyncListOp.Dirty:
                    if (oldItem.dataId != newItem.dataId ||
                        oldItem.level != newItem.level)
                        IsRecaching = true;
                    break;
                default:
                    IsRecaching = true;
                    break;
            }
            if (onSkillsOperation != null)
                onSkillsOperation.Invoke(operation, index, oldItem, newItem);
        }

        private void OnSkillUsagesOperation(LiteNetLibSyncListOp operation, int index, CharacterSkillUsage oldItem, CharacterSkillUsage newItem)
        {
            if (onSkillUsagesOperation != null)
                onSkillUsagesOperation.Invoke(operation, index, oldItem, newItem);
        }

        private void OnBuffsOperation(LiteNetLibSyncListOp operation, int index, CharacterBuff oldItem, CharacterBuff newItem)
        {
            // Update model's buffs effects
            CharacterModel.SetBuffs(buffs);
            if (FpsModel)
                FpsModel.SetBuffs(buffs);

            switch (operation)
            {
                case LiteNetLibSyncListOp.Add:
                case LiteNetLibSyncListOp.AddInitial:
                case LiteNetLibSyncListOp.Insert:
                    // Check last buff to update disallow status
                    if (buffs.Count > 0 && buffs[buffs.Count - 1].GetBuff().GetBuff().disallowMove)
                        StopMove();
                    break;
            }

            switch (operation)
            {
                case LiteNetLibSyncListOp.Set:
                case LiteNetLibSyncListOp.Dirty:
                    if (!string.Equals(oldItem.id, newItem.id) ||
                        oldItem.type != newItem.type ||
                        oldItem.dataId != newItem.dataId ||
                        oldItem.level != newItem.level)
                        IsRecaching = true;
                    break;
                default:
                    IsRecaching = true;
                    break;
            }

            if (onBuffsOperation != null)
                onBuffsOperation.Invoke(operation, index, oldItem, newItem);
        }

        private void OnEquipItemsOperation(LiteNetLibSyncListOp operation, int index, CharacterItem oldItem, CharacterItem newItem)
        {
            switch (operation)
            {
                case LiteNetLibSyncListOp.Set:
                case LiteNetLibSyncListOp.Dirty:
                    if (oldItem.IsDiffer(newItem, true, true, true, true))
                    {
                        MarkToUpdateAppearances();
                        IsRecaching = true;
                    }
                    else if (!Mathf.Approximately(oldItem.durability, newItem.durability))
                    {
                        IsRecaching = true;
                    }
                    else if (oldItem.amount != newItem.amount)
                    {
                        IsRecaching = true;
                    }
                    break;
                default:
                    MarkToUpdateAppearances();
                    IsRecaching = true;
                    break;
            }
            if (onEquipItemsOperation != null)
                onEquipItemsOperation.Invoke(operation, index, oldItem, newItem);
        }

        private void OnNonEquipItemsOperation(LiteNetLibSyncListOp operation, int index, CharacterItem oldItem, CharacterItem newItem)
        {
            switch (operation)
            {
                case LiteNetLibSyncListOp.Set:
                case LiteNetLibSyncListOp.Dirty:
                    if (oldItem.IsDiffer(newItem, true, true, true, true, checkAmount: true))
                        IsRecaching = true;
                    break;
                default:
                    IsRecaching = true;
                    break;
            }
            if (onNonEquipItemsOperation != null)
                onNonEquipItemsOperation.Invoke(operation, index, oldItem, newItem);
        }

        private void OnSummonsOperation(LiteNetLibSyncListOp operation, int index, CharacterSummon oldItem, CharacterSummon newItem)
        {
            IsRecaching = true;
            if (onSummonsOperation != null)
                onSummonsOperation.Invoke(operation, index, oldItem, newItem);
        }
        #endregion
    }
}
