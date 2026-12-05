using Insthync.ManagedUpdating;
using System.Collections.Generic;
using UnityEngine;

namespace MultiplayerARPG
{
    [DisallowMultipleComponent]
    public class CharacterSkillAndBuffComponent : BaseGameEntityComponent<BaseCharacterEntity>, IManagedUpdate
    {
        public const float SKILL_BUFF_UPDATE_DURATION = 1f;
        // Remaining durations count down locally on server and clients; only every Nth update is sent
        // (and flagged for saving). Removals are still sent at once. Logout / map change saves everything.
        public const int SKILL_BUFF_SYNC_EVERY_UPDATES = 10;
        public const string KEY_VEHICLE_BUFF = "<VEHICLE_BUFF>";
        // The client's 1 s countdown phase isn't the server's and can run up to 1 s ahead: it stops here, above 0, so a buff
        // (UI filters <= 0) or cooldown only ends when the server removes it
        private const float CLIENT_COUNTDOWN_FLOOR = 0.001f;

        private float _updatingTime;
        private int _updatesSinceDurationSync;
        private float _deltaTime;
        private Dictionary<string, CharacterRecoveryData> _recoveryBuffs;

        private void Start()
        {
            _recoveryBuffs = new Dictionary<string, CharacterRecoveryData>();
        }

        private void OnEnable()
        {
            UpdateManager.Register(this);
        }

        private void OnDisable()
        {
            UpdateManager.Unregister(this);
        }

        public void ManagedUpdate()
        {
            if (!Entity.IsServer)
            {
                UpdateClientCountdowns();
                return;
            }

            _deltaTime = Time.unscaledDeltaTime;
            _updatingTime += _deltaTime;

            if (Entity.IsDead())
                return;

            if (_updatingTime >= SKILL_BUFF_UPDATE_DURATION)
            {
                bool syncDurations = ++_updatesSinceDurationSync >= SKILL_BUFF_SYNC_EVERY_UPDATES;
                if (syncDurations)
                    _updatesSinceDurationSync = 0;
                SyncListCharacterBuff buffList = Entity.Buffs as SyncListCharacterBuff;
                SyncListCharacterSkillUsage skillUsageList = Entity.SkillUsages as SyncListCharacterSkillUsage;
                float tempDuration;
                CalculatedBuff tempCalculatedBuff;
                CharacterRecoveryData tempRecoveryData;
                int tempCount;
                // Removing mount if it should
                if (!Entity.PassengingVehicleEntity.IsNull())
                {
                    CharacterMount mount = Entity.Mount;
                    tempCalculatedBuff = Entity.PassengingVehicleEntity.GetBuff();
                    if (mount.ShouldRemove(Entity))
                    {
                        _recoveryBuffs.Remove(KEY_VEHICLE_BUFF);
                        Entity.ExitVehicleAndForget();
                    }
                    else
                    {
                        mount.Update(Entity.PassengingVehicleEntity, _updatingTime);
                        Entity.Mount = mount;
                        tempDuration = tempCalculatedBuff.GetDuration();
                        // If duration is 0, damages / recoveries will applied immediately, so don't apply it here
                        if (tempDuration > 0f)
                        {
                            if (!_recoveryBuffs.TryGetValue(KEY_VEHICLE_BUFF, out tempRecoveryData))
                            {
                                tempRecoveryData = new CharacterRecoveryData(Entity);
                                tempRecoveryData.SetupByBuff(CharacterBuff.Empty, tempCalculatedBuff);
                                _recoveryBuffs.Add(KEY_VEHICLE_BUFF, tempRecoveryData);
                            }
                            tempRecoveryData.Apply(1 / tempDuration * _updatingTime);
                        }
                    }
                }
                // Removing summons if it should
                if (!Entity.IsDead())
                {
                    tempCount = Entity.Summons.Count;
                    CharacterSummon summon;
                    for (int i = tempCount - 1; i >= 0; --i)
                    {
                        summon = Entity.Summons[i];
                        tempCalculatedBuff = summon.GetBuff();
                        if (summon.ShouldRemove(Entity))
                        {
                            _recoveryBuffs.Remove(summon.id);
                            Entity.Summons.RemoveAt(i);
                            summon.UnSummon(Entity);
                        }
                        else
                        {
                            summon.Update(Entity, _updatingTime);
                            Entity.Summons[i] = summon;
                            tempDuration = tempCalculatedBuff.GetDuration();
                            // If duration is 0, damages / recoveries will applied immediately, so don't apply it here
                            if (tempDuration > 0f)
                            {
                                if (!_recoveryBuffs.TryGetValue(summon.id, out tempRecoveryData))
                                {
                                    tempRecoveryData = new CharacterRecoveryData(Entity);
                                    tempRecoveryData.SetupByBuff(CharacterBuff.Empty, tempCalculatedBuff);
                                    _recoveryBuffs.Add(summon.id, tempRecoveryData);
                                }
                                tempRecoveryData.Apply(1 / tempDuration * _updatingTime);
                            }
                        }
                        // Don't update next buffs if character dead
                        if (Entity.IsDead())
                            break;
                    }
                }
                // Can mount by buffs, so prepare data here
                bool foundBuffMount = false;
                // Removing buffs if it should
                if (!Entity.IsDead())
                {
                    tempCount = Entity.Buffs.Count;
                    CharacterBuff buff;
                    for (int i = tempCount - 1; i >= 0; --i)
                    {
                        buff = Entity.Buffs[i];
                        tempCalculatedBuff = buff.GetBuff();
                        if (buff.ShouldRemove())
                        {
                            _recoveryBuffs.Remove(buff.id);
                            Entity.OnRemoveBuff(buff, BuffRemoveReasons.Timeout);
                            Entity.Buffs.RemoveAt(i);
                        }
                        else
                        {
                            buff.Update(_updatingTime);
                            if (syncDurations || buffList == null)
                                Entity.Buffs[i] = buff;
                            else
                                buffList.SetWithoutSync(i, buff);
                            tempDuration = tempCalculatedBuff.GetDuration();
                            // If duration is 0, damages / recoveries will applied immediately, so don't apply it here
                            if (tempDuration > 0f)
                            {
                                if (!_recoveryBuffs.TryGetValue(buff.id, out tempRecoveryData))
                                {
                                    tempRecoveryData = new CharacterRecoveryData(Entity);
                                    tempRecoveryData.SetupByBuff(buff, tempCalculatedBuff);
                                    _recoveryBuffs.Add(buff.id, tempRecoveryData);
                                }
                                tempRecoveryData.Apply(1 / tempDuration * _updatingTime);
                            }
                            // Mount
                            if (!foundBuffMount && tempCalculatedBuff.TryGetMount(out BuffMount tempBuffMount))
                            {
                                foundBuffMount = true;
                                int tempMountLevel = tempCalculatedBuff.GetMountLevel();
                                if (Entity.IsDifferMount(MountType.Buff, buff.id, tempMountLevel))
                                    Entity.SpawnMount(MountType.Buff, buff.id, 0f, tempMountLevel, 0);
                            }
                        }
                        // Don't update next buffs if character dead
                        if (Entity.IsDead())
                            break;
                    }
                }
                // Removing skill usages if it should
                if (!Entity.IsDead())
                {
                    tempCount = Entity.SkillUsages.Count;
                    CharacterSkillUsage skillUsage;
                    for (int i = tempCount - 1; i >= 0; --i)
                    {
                        skillUsage = Entity.SkillUsages[i];
                        if (skillUsage.ShouldRemove())
                        {
                            Entity.SkillUsages.RemoveAt(i);
                        }
                        else
                        {
                            skillUsage.Update(_updatingTime);
                            if (syncDurations || skillUsageList == null)
                                Entity.SkillUsages[i] = skillUsage;
                            else
                                skillUsageList.SetWithoutSync(i, skillUsage);
                        }
                    }
                }
                _updatingTime = 0;
            }
        }

        /// <summary>
        /// Mirrors the server's countdown on clients, which only get the remaining durations every
        /// SKILL_BUFF_SYNC_EVERY_UPDATES updates. Removal is left to the server.
        /// </summary>
        private void UpdateClientCountdowns()
        {
            _updatingTime += Time.unscaledDeltaTime;
            if (Entity.IsDead() || _updatingTime < SKILL_BUFF_UPDATE_DURATION)
                return;
            if (Entity.Buffs is SyncListCharacterBuff buffList)
            {
                for (int i = 0; i < buffList.Count; ++i)
                {
                    CharacterBuff buff = buffList[i];
                    if (buff.buffRemainsDuration <= CLIENT_COUNTDOWN_FLOOR)
                        continue;
                    buff.Update(_updatingTime);
                    buff.buffRemainsDuration = Mathf.Max(buff.buffRemainsDuration, CLIENT_COUNTDOWN_FLOOR);
                    buffList.SetWithoutSync(i, buff);
                }
            }
            if (Entity.SkillUsages is SyncListCharacterSkillUsage skillUsageList)
            {
                for (int i = 0; i < skillUsageList.Count; ++i)
                {
                    CharacterSkillUsage skillUsage = skillUsageList[i];
                    if (skillUsage.coolDownRemainsDuration <= CLIENT_COUNTDOWN_FLOOR)
                        continue;
                    skillUsage.Update(_updatingTime);
                    skillUsage.coolDownRemainsDuration = Mathf.Max(skillUsage.coolDownRemainsDuration, CLIENT_COUNTDOWN_FLOOR);
                    skillUsageList.SetWithoutSync(i, skillUsage);
                }
            }
            _updatingTime = 0;
        }

        public void OnAttack()
        {
            CharacterDataCache cache = Entity.CachedData;
            if (!cache.HavingChanceToRemoveBuffWhenAttack)
                return;
            bool stillHavingChance = false;
            CharacterBuff buff;
            float chance;
            for (int i = Entity.Buffs.Count - 1; i >= 0; --i)
            {
                buff = Entity.Buffs[i];
                chance = buff.GetBuff().GetRemoveBuffWhenAttackChance();
                if (chance > 0)
                {
                    if (Random.value > chance)
                    {
                        stillHavingChance = true;
                        continue;
                    }
                    Entity.OnRemoveBuff(buff, BuffRemoveReasons.RemoveByAttackRemoveChance);
                    Entity.Buffs.RemoveAt(i);
                }
            }
            if (!stillHavingChance)
                cache.ClearChanceToRemoveBuffWhenAttack();
        }

        public void OnAttacked()
        {
            CharacterDataCache cache = Entity.CachedData;
            if (!cache.HavingChanceToRemoveBuffWhenAttacked)
                return;
            bool stillHavingChance = false;
            CharacterBuff buff;
            float chance;
            for (int i = Entity.Buffs.Count - 1; i >= 0; --i)
            {
                buff = Entity.Buffs[i];
                chance = buff.GetBuff().GetRemoveBuffWhenAttackedChance();
                if (chance > 0)
                {
                    if (Random.value > chance)
                    {
                        stillHavingChance = true;
                        continue;
                    }
                    Entity.OnRemoveBuff(buff, BuffRemoveReasons.RemoveByAttackedRemoveChance);
                    Entity.Buffs.RemoveAt(i);
                }
            }
            if (!stillHavingChance)
                cache.ClearChanceToRemoveBuffWhenAttacked();
        }

        public void OnUseSkill()
        {
            CharacterDataCache cache = Entity.CachedData;
            if (!cache.HavingChanceToRemoveBuffWhenUseSkill)
                return;
            bool stillHavingChance = false;
            CharacterBuff buff;
            float chance;
            for (int i = Entity.Buffs.Count - 1; i >= 0; --i)
            {
                buff = Entity.Buffs[i];
                chance = buff.GetBuff().GetRemoveBuffWhenUseSkillChance();
                if (chance > 0)
                {
                    if (Random.value > chance)
                    {
                        stillHavingChance = true;
                        continue;
                    }
                    Entity.OnRemoveBuff(buff, BuffRemoveReasons.RemoveByUseSkillRemoveChance);
                    Entity.Buffs.RemoveAt(i);
                }
            }
            if (!stillHavingChance)
                cache.ClearChanceToRemoveBuffWhenUseSkill();
        }

        public void OnUseItem()
        {
            CharacterDataCache cache = Entity.CachedData;
            if (!cache.HavingChanceToRemoveBuffWhenUseItem)
                return;
            bool stillHavingChance = false;
            CharacterBuff buff;
            float chance;
            for (int i = Entity.Buffs.Count - 1; i >= 0; --i)
            {
                buff = Entity.Buffs[i];
                chance = buff.GetBuff().GetRemoveBuffWhenUseItemChance();
                if (chance > 0)
                {
                    if (Random.value > chance)
                    {
                        stillHavingChance = true;
                        continue;
                    }
                    Entity.OnRemoveBuff(buff, BuffRemoveReasons.RemoveByUseItemRemoveChance);
                    Entity.Buffs.RemoveAt(i);
                }
            }
            if (!stillHavingChance)
                cache.ClearChanceToRemoveBuffWhenUseItem();
        }

        public void OnPickupItem()
        {
            CharacterDataCache cache = Entity.CachedData;
            if (!cache.HavingChanceToRemoveBuffWhenPickupItem)
                return;
            bool stillHavingChance = false;
            CharacterBuff buff;
            float chance;
            for (int i = Entity.Buffs.Count - 1; i >= 0; --i)
            {
                buff = Entity.Buffs[i];
                chance = buff.GetBuff().GetRemoveBuffWhenPickupItemChance();
                if (chance > 0)
                {
                    if (Random.value > chance)
                    {
                        stillHavingChance = true;
                        continue;
                    }
                    Entity.OnRemoveBuff(buff, BuffRemoveReasons.RemoveByPickupChance);
                    Entity.Buffs.RemoveAt(i);
                }
            }
            if (!stillHavingChance)
                cache.ClearChanceToRemoveBuffWhenPickupItem();
        }
    }
}
