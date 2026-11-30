// ce scability: #53

using Cysharp.Text;
using Cysharp.Threading.Tasks;
using LiteNetLibManager;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace MultiplayerARPG.MMO
{
    public partial class MapNetworkManager
    {
#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        /// <summary>
        /// Load data repeatedly until it loaded
        /// </summary>
        /// <param name="storageId"></param>
        /// <returns></returns>
        internal async UniTask LoadStorageRoutine(StorageId storageId)
        {
            if (_loadingStorageIds.Contains(storageId))
            {
                do { await UniTask.Delay(100); } while (_loadingStorageIds.Contains(storageId));
                return;
            }
            _loadingStorageIds.Add(storageId);
            DatabaseApiResult<GetStorageItemsResp> resp;
            do
            {
                resp = await DatabaseClient.GetStorageItemsAsync(new GetStorageItemsReq()
                {
                    StorageType = storageId.storageType,
                    StorageOwnerId = storageId.storageOwnerId,
                });
            } while (!resp.IsSuccess);
            ServerStorageHandlers.SetStorageItems(storageId, resp.Response.StorageItems);
            _loadingStorageIds.TryRemove(storageId);
        }
#endif

#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        /// <summary>
        /// Load data repeatedly until it loaded
        /// </summary>
        /// <param name="id"></param>
        /// <returns></returns>
        internal async UniTask LoadPartyRoutine(int id, bool clearCache = false)
        {
            if (id <= 0)
                return;
            if (_loadingPartyIds.Contains(id))
            {
                do { await UniTask.Delay(100); } while (_loadingPartyIds.Contains(id));
                return;
            }
            _loadingPartyIds.Add(id);
            _loadedPartyTimes.TryRemove(id, out _);
            DatabaseApiResult<PartyResp> resp;
            do
            {
                resp = await DatabaseClient.GetPartyAsync(new GetPartyReq()
                {
                    PartyId = id,
                    ForceClearCache = clearCache,
                });
            } while (!resp.IsSuccess);
            _loadedPartyTimes[id] = Time.unscaledTime;
            ServerPartyHandlers.SetParty(id, resp.Response.PartyData);
            _loadingPartyIds.TryRemove(id);
        }
#endif

#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        /// <summary>
        /// Load data repeatedly until it loaded
        /// </summary>
        /// <param name="id"></param>
        /// <returns></returns>
        internal async UniTask LoadGuildRoutine(int id, bool clearCache = false)
        {
            if (id <= 0)
                return;
            if (_loadingGuildIds.Contains(id))
            {
                do { await UniTask.Delay(100); } while (_loadingGuildIds.Contains(id));
                return;
            }
            _loadingGuildIds.Add(id);
            _loadedGuildTimes.TryRemove(id, out _);
            DatabaseApiResult<GuildResp> resp;
            do
            {
                resp = await DatabaseClient.GetGuildAsync(new GetGuildReq()
                {
                    GuildId = id,
                    ForceClearCache = clearCache,
                });
            } while (!resp.IsSuccess);
            _loadedGuildTimes[id] = Time.unscaledTime;
            ServerGuildHandlers.SetGuild(id, resp.Response.GuildData);
            _loadingGuildIds.TryRemove(id);
        }

        /// <summary>
        /// Reloads the cached parties and guilds whose cache time ran out, and forgets the ones nobody in this map
        /// belongs to or is invited to
        /// </summary>
        private void UpdateSocialGroupCaches(float currentTime)
        {
            foreach (var kv in _loadedPartyTimes)
            {
                if (currentTime - kv.Value > PARTY_CACHE_EXPIRING && !_loadingPartyIds.Contains(kv.Key))
                {
                    if (IsPartyInUse(kv.Key))
                    {
                        LoadPartyRoutine(kv.Key).Forget();
                    }
                    else
                    {
                        // Nobody of it is in this map, it is loaded when one of them enters. Loading it again
                        // would go on until the server stops, for every party there ever was, disbanded ones too
                        _loadedPartyTimes.TryRemove(kv.Key, out _);
                        ServerPartyHandlers.RemoveParty(kv.Key);
                    }
                }
            }
            foreach (var kv in _loadedGuildTimes)
            {
                if (currentTime - kv.Value > GUILD_CACHE_EXPIRING && !_loadingGuildIds.Contains(kv.Key))
                {
                    if (IsGuildInUse(kv.Key))
                    {
                        LoadGuildRoutine(kv.Key).Forget();
                    }
                    else
                    {
                        // Nobody of it is in this map, it is loaded when one of them enters
                        _loadedGuildTimes.TryRemove(kv.Key, out _);
                        ServerGuildHandlers.RemoveGuild(kv.Key);
                    }
                }
            }
            // The parties and guilds which were made in this map were never loaded, so nothing above forgets them
            if (currentTime - _lastForgetUnusedSocialGroupsTime >= PARTY_CACHE_EXPIRING)
            {
                _lastForgetUnusedSocialGroupsTime = currentTime;
                foreach (PartyData party in ServerPartyHandlers.GetParties())
                {
                    if (party != null && !_loadedPartyTimes.ContainsKey(party.id) && !_loadingPartyIds.Contains(party.id) && !IsPartyInUse(party.id))
                        ServerPartyHandlers.RemoveParty(party.id);
                }
                foreach (GuildData guild in ServerGuildHandlers.GetGuilds())
                {
                    if (guild != null && !_loadedGuildTimes.ContainsKey(guild.id) && !_loadingGuildIds.Contains(guild.id) && !IsGuildInUse(guild.id))
                        ServerGuildHandlers.RemoveGuild(guild.id);
                }
            }
        }

        /// <summary>
        /// Is a member of the party in this map, or someone who was invited to it?
        /// </summary>
        private bool IsPartyInUse(int partyId)
        {
            foreach (IPlayerCharacterData playerCharacter in ServerUserHandlers.GetPlayerCharacters())
            {
                if (playerCharacter == null)
                    continue;
                if (playerCharacter.PartyId == partyId || ServerPartyHandlers.HasPartyInvitation(partyId, playerCharacter.Id))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Is a member of the guild in this map, or someone who was invited to it?
        /// </summary>
        private bool IsGuildInUse(int guildId)
        {
            foreach (IPlayerCharacterData playerCharacter in ServerUserHandlers.GetPlayerCharacters())
            {
                if (playerCharacter == null)
                    continue;
                if (playerCharacter.GuildId == guildId || ServerGuildHandlers.HasGuildInvitation(guildId, playerCharacter.Id))
                    return true;
            }
            return false;
        }
#endif


#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        internal async UniTask<bool> SaveStorage(StorageId storageId, List<CharacterItem> storageItems, bool deleteStorageReservation)
        {
            if (savingStorageIds.Contains(storageId))
                return false;
            savingStorageIds.Add(storageId);
            // Update building
            var updateResult = await DatabaseClient.UpdateStorageItemsAsync(new UpdateStorageItemsReq()
            {
                StorageType = storageId.storageType,
                StorageOwnerId = storageId.storageOwnerId,
                StorageItems = storageItems,
                DeleteStorageReservation = deleteStorageReservation,
            });
            // Update done, clear pending status data
            savingStorageIds.TryRemove(storageId);
            if (LogDebug)
                Logging.Log(LogTag, $"Storage [{storageId}] Saved, Success? {updateResult.IsSuccess}");
            return updateResult.IsSuccess;
        }
#endif

#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        internal async UniTask<bool> WaitAndSaveStorage(StorageId storageId, List<CharacterItem> storageItems, bool deleteStorageReservation, CancellationToken cancellationToken, byte retireAttempts = 30, int retireDelayMs = 100)
        {
            int count = 0;
            while (!await SaveStorage(storageId, storageItems, deleteStorageReservation))
            {
                count++;
                if (count > retireAttempts)
                    return false;
                await UniTask.Delay(retireDelayMs, cancellationToken: cancellationToken);
            }
            return true;
        }
#endif

#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        internal async UniTask<bool> WaitAndSaveStorage(StorageId storageId, List<CharacterItem> storageItems, bool deleteStorageReservation, byte retireAttempts = 30, int retireDelayMs = 100)
        {
            int count = 0;
            while (!await SaveStorage(storageId, storageItems, deleteStorageReservation))
            {
                count++;
                if (count > retireAttempts)
                    return false;
                await UniTask.Delay(retireDelayMs);
            }
            return true;
        }
#endif

#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        private List<CharacterBuff> BuildSummonBuffsForSave(TransactionUpdateCharacterState state, PlayerCharacterData savingCharacterData)
        {
            List<CharacterBuff> summonBuffs = new List<CharacterBuff>();
            if (!state.Has(TransactionUpdateCharacterState.Summons))
                return summonBuffs;

            CharacterSummon tempSummon;
            CharacterBuff tempBuff;
            for (int i = 0; i < savingCharacterData.Summons.Count; ++i)
            {
                tempSummon = savingCharacterData.Summons[i];
                if (tempSummon.CacheEntity == null || tempSummon.CacheEntity.Buffs == null || tempSummon.CacheEntity.Buffs.Count == 0)
                    continue;

                for (int j = 0; j < tempSummon.CacheEntity.Buffs.Count; ++j)
                {
                    tempBuff = tempSummon.CacheEntity.Buffs[j];
                    summonBuffs.Add(new CharacterBuff()
                    {
                        id = ZString.Concat(savingCharacterData.Id, '_', i, '_', j),
                        type = tempBuff.type,
                        dataId = tempBuff.dataId,
                        level = tempBuff.level,
                        buffRemainsDuration = tempBuff.buffRemainsDuration,
                    });
                }
            }

            return summonBuffs;
        }

        private static void ApplyCharacterMapSaveData(PlayerCharacterData savingCharacterData,
            bool changeMap, string mapName,
            Vector3 position, bool overrideRotation, Vector3 rotation)
        {
            if (!changeMap)
                return;

            savingCharacterData.CurrentMapName = mapName;
            savingCharacterData.CurrentPosition = position;
            if (overrideRotation)
                savingCharacterData.CurrentRotation = rotation;
        }

        internal async UniTask<bool> SaveCharacter(TransactionUpdateCharacterState state, PlayerCharacterData savingCharacterData,
            bool changeMap = false, string mapName = "",
            Vector3 position = default, bool overrideRotation = false, Vector3 rotation = default)
        {
            if (savingCharacters.Contains(savingCharacterData.Id))
                return false;

            ApplyCharacterMapSaveData(savingCharacterData, changeMap, mapName, position, overrideRotation, rotation);
            List<CharacterBuff> summonBuffs = BuildSummonBuffsForSave(state, savingCharacterData);

            savingCharacters.Add(savingCharacterData.Id);
            var updateResult = await DatabaseClient.UpdateCharacterAsync(new UpdateCharacterReq()
            {
                State = state,
                CharacterData = savingCharacterData,
                SummonBuffs = summonBuffs,
                DeleteStorageReservation = cancellingReserveStorageCharacterIds.Contains(savingCharacterData.Id),
            });
            cancellingReserveStorageCharacterIds.TryRemove(savingCharacterData.Id);
            savingCharacters.TryRemove(savingCharacterData.Id);
            if (LogDebug)
                Logging.Log(LogTag, $"Character [{savingCharacterData.Id}] Save Enqueued, Success? {updateResult.IsSuccess}");
            return updateResult.IsSuccess;
        }

        internal async UniTask<bool> ForceSaveCharacter(TransactionUpdateCharacterState state, PlayerCharacterData savingCharacterData,
            bool changeMap = false, string mapName = "",
            Vector3 position = default, bool overrideRotation = false, Vector3 rotation = default)
        {
            ApplyCharacterMapSaveData(savingCharacterData, changeMap, mapName, position, overrideRotation, rotation);
            List<CharacterBuff> summonBuffs = BuildSummonBuffsForSave(state, savingCharacterData);

            int waitLoops = 0;
            while (savingCharacters.Contains(savingCharacterData.Id))
            {
                waitLoops++;
                if (waitLoops > 300)
                    break;
                await UniTask.Delay(50);
            }

            savingCharacters.Add(savingCharacterData.Id);
            var updateResult = await DatabaseClient.UpdateCharacterAsync(new UpdateCharacterReq()
            {
                State = state,
                CharacterData = savingCharacterData,
                SummonBuffs = summonBuffs,
                DeleteStorageReservation = true,
            });
            cancellingReserveStorageCharacterIds.TryRemove(savingCharacterData.Id);
            savingCharacters.TryRemove(savingCharacterData.Id);
            if (LogDebug)
                Logging.Log(LogTag, $"Character [{savingCharacterData.Id}] Forced Save Enqueued, Success? {updateResult.IsSuccess}");
            return updateResult.IsSuccess;
        }
#endif

#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        internal async UniTask<bool> WaitAndSaveCharacter(TransactionUpdateCharacterState state, PlayerCharacterData savingCharacterData, CancellationToken cancellationToken,
            bool changeMap = false, string mapName = "",
            Vector3 position = default, bool overrideRotation = false, Vector3 rotation = default,
            byte retireAttempts = 30, int retireDelayMs = 100)
        {
            int count = 0;
            while (!await SaveCharacter(state, savingCharacterData, changeMap, mapName, position, overrideRotation, rotation))
            {
                count++;
                if (count > retireAttempts)
                    return false;
                await UniTask.Delay(retireDelayMs, cancellationToken: cancellationToken);
            }
            return true;
        }
#endif

#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        internal async UniTask<bool> WaitAndSaveCharacter(TransactionUpdateCharacterState state, PlayerCharacterData savingCharacterData,
            bool changeMap = false, string mapName = "",
            Vector3 position = default, bool overrideRotation = false, Vector3 rotation = default,
            byte retireAttempts = 30, int retireDelayMs = 100)
        {
            int count = 0;
            while (!await SaveCharacter(state, savingCharacterData, changeMap, mapName, position, overrideRotation, rotation))
            {
                count++;
                if (count > retireAttempts)
                    return false;
                await UniTask.Delay(retireDelayMs);
            }
            return true;
        }
#endif

#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        internal async UniTask<bool> WaitAndForceSaveCharacter(TransactionUpdateCharacterState state, PlayerCharacterData savingCharacterData, CancellationToken cancellationToken,
            bool changeMap = false, string mapName = "",
            Vector3 position = default, bool overrideRotation = false, Vector3 rotation = default,
            byte retireAttempts = 60, int retireDelayMs = 100)
        {
            int count = 0;
            while (!await ForceSaveCharacter(state, savingCharacterData, changeMap, mapName, position, overrideRotation, rotation))
            {
                count++;
                if (count > retireAttempts)
                    return false;
                await UniTask.Delay(retireDelayMs, cancellationToken: cancellationToken);
            }
            return true;
        }
#endif

#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        internal async UniTask<bool> WaitAndForceSaveCharacter(TransactionUpdateCharacterState state, PlayerCharacterData savingCharacterData,
            bool changeMap = false, string mapName = "",
            Vector3 position = default, bool overrideRotation = false, Vector3 rotation = default,
            byte retireAttempts = 60, int retireDelayMs = 100)
        {
            int count = 0;
            while (!await ForceSaveCharacter(state, savingCharacterData, changeMap, mapName, position, overrideRotation, rotation))
            {
                count++;
                if (count > retireAttempts)
                    return false;
                await UniTask.Delay(retireDelayMs);
            }
            return true;
        }
#endif

#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        internal async UniTask<bool> SaveBuilding(TransactionUpdateBuildingState state, BuildingSaveData savingBuildingData)
        {
            if (savingBuildings.Contains(savingBuildingData.Id))
                return false;
            savingBuildings.Add(savingBuildingData.Id);
            var updateResult = await DatabaseClient.UpdateBuildingAsync(new UpdateBuildingReq()
            {
                State = state,
                ChannelId = BuildingPersistenceChannelId,
                MapName = CurrentMapInfo.Id,
                BuildingData = savingBuildingData,
            });
            savingBuildings.TryRemove(savingBuildingData.Id);
            if (LogDebug)
                Logging.Log(LogTag, $"Building [{savingBuildingData.Id}] Save Enqueued, Success? {updateResult.IsSuccess}");
            return updateResult.IsSuccess;
        }

        internal async UniTask<bool> ForceSaveBuilding(TransactionUpdateBuildingState state, BuildingSaveData savingBuildingData)
        {
            int waitLoops = 0;
            while (savingBuildings.Contains(savingBuildingData.Id))
            {
                waitLoops++;
                if (waitLoops > 300)
                    break;
                await UniTask.Delay(50);
            }

            savingBuildings.Add(savingBuildingData.Id);
            var updateResult = await DatabaseClient.UpdateBuildingAsync(new UpdateBuildingReq()
            {
                State = state,
                ChannelId = BuildingPersistenceChannelId,
                MapName = CurrentMapInfo.Id,
                BuildingData = savingBuildingData,
            });
            savingBuildings.TryRemove(savingBuildingData.Id);
            if (LogDebug)
                Logging.Log(LogTag, $"Building [{savingBuildingData.Id}] Forced Save Enqueued, Success? {updateResult.IsSuccess}");
            return updateResult.IsSuccess;
        }
#endif

#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        internal async UniTask<bool> WaitAndSaveBuilding(TransactionUpdateBuildingState state, BuildingSaveData savingBuildingData, CancellationToken cancellationToken, byte retireAttempts = 30, int retireDelayMs = 100)
        {
            int count = 0;
            while (!await SaveBuilding(state, savingBuildingData))
            {
                count++;
                if (count > retireAttempts)
                    return false;
                await UniTask.Delay(retireDelayMs, cancellationToken: cancellationToken);
            }
            return true;
        }
#endif

#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        internal async UniTask<bool> WaitAndSaveBuilding(TransactionUpdateBuildingState state, BuildingSaveData savingBuildingData, byte retireAttempts = 30, int retireDelayMs = 100)
        {
            int count = 0;
            while (!await SaveBuilding(state, savingBuildingData))
            {
                count++;
                if (count > retireAttempts)
                    return false;
                await UniTask.Delay(retireDelayMs);
            }
            return true;
        }
#endif

#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        internal async UniTask<bool> WaitAndForceSaveBuilding(TransactionUpdateBuildingState state, BuildingSaveData savingBuildingData, CancellationToken cancellationToken, byte retireAttempts = 60, int retireDelayMs = 100)
        {
            int count = 0;
            while (!await ForceSaveBuilding(state, savingBuildingData))
            {
                count++;
                if (count > retireAttempts)
                    return false;
                await UniTask.Delay(retireDelayMs, cancellationToken: cancellationToken);
            }
            return true;
        }
#endif

#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        internal async UniTask<bool> WaitAndForceSaveBuilding(TransactionUpdateBuildingState state, BuildingSaveData savingBuildingData, byte retireAttempts = 60, int retireDelayMs = 100)
        {
            int count = 0;
            while (!await ForceSaveBuilding(state, savingBuildingData))
            {
                count++;
                if (count > retireAttempts)
                    return false;
                await UniTask.Delay(retireDelayMs);
            }
            return true;
        }
#endif

#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        public override async UniTask<BuildingEntity> CreateBuildingEntity(BuildingSaveData saveData, bool initialize)
        {
            if (!initialize)
            {
                await DatabaseClient.CreateBuildingAsync(new CreateBuildingReq()
                {
                    ChannelId = BuildingPersistenceChannelId,
                    MapName = CurrentMapInfo.Id,
                    BuildingData = saveData,
                });
            }
            BuildingEntity entity = await base.CreateBuildingEntity(saveData, initialize);
            // Add updater if it is not existed
            if (!entity.TryGetComponent<BuildingDataUpdater>(out _))
                entity.gameObject.AddComponent<BuildingDataUpdater>();
            return entity;
        }
#endif

#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        public override async UniTask DestroyBuildingEntity(string id, bool isSceneObject)
        {
            if (!isSceneObject)
                await DestroyBuildingEntityRoutine(id);
            await base.DestroyBuildingEntity(id, isSceneObject);
        }

        internal async UniTask DestroyBuildingEntityRoutine(string id)
        {
            await DatabaseClient.DeleteBuildingAsync(new DeleteBuildingReq()
            {
                ChannelId = BuildingPersistenceChannelId,
                MapName = CurrentMapInfo.Id,
                BuildingId = id
            });
        }
#endif
    }
}
