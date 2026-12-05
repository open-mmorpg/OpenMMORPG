// ce stability: #46

using ConcurrentCollections;
using Cysharp.Threading.Tasks;
#if !DISABLE_ADDRESSABLES
using Insthync.AddressableAssetTools;
#endif
using Insthync.DevExtension;
using LiteNetLib;
using LiteNetLib.Utils;
using LiteNetLibManager;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using Unity.Collections;
using Unity.Jobs;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace MultiplayerARPG
{
    [AutoStaticsCleanup]
    public abstract partial class BaseGameNetworkManager : LiteNetLibGameManager
    {
        public const string CHAT_SYSTEM_ANNOUNCER_SENDER = "SYSTEM_ANNOUNCER";
        public const float UPDATE_ONLINE_CHARACTER_DURATION = 1f;
        public const float UPDATE_TIME_OF_DAY_DURATION = 5f;
        public const string INSTANTIATES_OBJECTS_DELAY_STATE_KEY = "INSTANTIATES_OBJECTS_DELAY";
        public const float INSTANTIATES_OBJECTS_DELAY = 1f;

        [NoAutoStaticsCleanup]
        protected static readonly NetDataWriter s_Writer = new NetDataWriter(true, 1024);

        public static BaseGameNetworkManager Singleton { get; protected set; }
        protected GameInstance CurrentGameInstance { get { return GameInstance.Singleton; } }
        // Others
        public ILagCompensationManager LagCompensationManager { get; protected set; }
        public IHitRegistrationManager HitRegistrationManager { get; protected set; }

        //Grid Manager for AOI system and Quantizing positions, it will be used if interest manager is not set
        public IBaseGridManagerComponenent GridManager { get; protected set; }
        public BaseGameNetworkManagerComponent[] ManagerComponents { get; private set; }

        public bool IsTemporarilyClose { get; set; } = false;
        public string ChannelId { get; set; } = string.Empty;
        public string ChannelTitle { get; set; } = string.Empty;
        public string ChannelDescription { get; set; } = string.Empty;
        public string ChannelTag { get; set; } = string.Empty;
        public string ChannelPassword { get; set; } = string.Empty;
        public BaseMapInfo MapInfo { get; protected set; } = null;
        public static BaseMapInfo CurrentMapInfo => Singleton == null ? null : Singleton.MapInfo;
        // Spawn entities events
        public LiteNetLibLoadSceneEvent onSpawnEntitiesStart = new LiteNetLibLoadSceneEvent();
        public LiteNetLibLoadSceneEvent onSpawnEntitiesProgress = new LiteNetLibLoadSceneEvent();
        public LiteNetLibLoadSceneEvent onSpawnEntitiesFinish = new LiteNetLibLoadSceneEvent();
        // Other events
        /// <summary>
        /// ConnectionID, PlayerCharacterEntity
        /// </summary>
        public event System.Action<long, BasePlayerCharacterEntity> onRegisterCharacter;
        /// <summary>
        /// ConnectionID, CharacterID, UserID
        /// </summary>
        public event System.Action<long, string, string> onUnregisterCharacter;
        /// <summary>
        /// ConnectionID, UserID
        /// </summary>
        public event System.Action<long, string> onRegisterUser;
        /// <summary>
        /// ConnectionID, UserID
        /// </summary>
        public event System.Action<long, string> onUnregisterUser;
        // Private variables
        protected float _updateOnlineCharactersCountDown;
        protected float _updateTimeOfDayCountDown;
        protected float _serverSceneLoadedTime;
        protected float _clientSceneLoadedTime;

        internal readonly ConcurrentHashSet<int> proceedingGuildIds = new ConcurrentHashSet<int>();
        internal readonly ConcurrentHashSet<int> proceedingPartyIds = new ConcurrentHashSet<int>();
        internal readonly ConcurrentHashSet<long> proceedingConnectionIds = new ConcurrentHashSet<long>();

        // Instantiate object allowing status
        /// <summary>
        /// For backward compatibility, should use `_serverReadyToInstantiateObjectsStates` instead.
        /// </summary>
        protected ConcurrentDictionary<string, bool> _readyToInstantiateObjectsStates { get { return _serverReadyToInstantiateObjectsStates; } set { _serverReadyToInstantiateObjectsStates = value; } }
        protected ConcurrentDictionary<string, bool> _serverReadyToInstantiateObjectsStates = new ConcurrentDictionary<string, bool>();
        public ConcurrentDictionary<string, bool> ServerReadyToInstantiateObjectsStates => _serverReadyToInstantiateObjectsStates;
        protected ConcurrentDictionary<string, bool> _clientReadyToInstantiateObjectsStates = new ConcurrentDictionary<string, bool>();
        public ConcurrentDictionary<string, bool> ClientReadyToInstantiateObjectsStates => _clientReadyToInstantiateObjectsStates;

        /// <summary>
        /// For backward compatibility, should use `_isServerReadyToInstantiateObjects` instead.
        /// </summary>
        protected bool _isReadyToInstantiateObjects { get { return _isServerReadyToInstantiateObjects; } set { _isServerReadyToInstantiateObjects = value; } }
        protected bool _isServerReadyToInstantiateObjects;
        protected bool _isClientReadyToInstantiateObjects;

        /// <summary>
        /// For backward compatibility, should use `_isServerReadyToInstantiatePlayers` instead.
        /// </summary>
        protected bool _isReadyToInstantiatePlayers { get { return _isServerReadyToInstantiatePlayers; } set { _isServerReadyToInstantiatePlayers = value; } }
        protected bool _isServerReadyToInstantiatePlayers;

        protected readonly ConcurrentDictionary<uint, UITextKeys> _enterGameRequestResponseMessages = new ConcurrentDictionary<uint, UITextKeys>();
        protected readonly ConcurrentDictionary<uint, UITextKeys> _clientReadyRequestResponseMessages = new ConcurrentDictionary<uint, UITextKeys>();
        protected readonly ConcurrentDictionary<uint, IEntityMovementDataHandler> _entityMovementDataHandlers = new ConcurrentDictionary<uint, IEntityMovementDataHandler>();
        public ConcurrentDictionary<uint, IEntityMovementDataHandler> EntityMovementDataHandlers => _entityMovementDataHandlers;
        // The handlers this tick's send pass wrote; their one-shot flags are consumed after its last player
        protected readonly EntityMovementServerStateFlagsPass _serverStateFlagsPass = new EntityMovementServerStateFlagsPass();
        private readonly List<uint> _movementSubscribingObjectIds = new List<uint>();
        // CreateMovementData doesn't depend on the receiver, so build it once per entity per tick, not once per player that sees it
        private struct CachedMovement
        {
            public MovementData data;
            public List<EntityMovementForceApplier> forceAppliers;
        }
        private readonly Dictionary<uint, CachedMovement> _movementCache = new Dictionary<uint, CachedMovement>();
        // Each entity's handler and kind, looked up once per tick instead of once per receiver that sees it
        private enum MovementGatherKind : byte { Skip, Quantized, NonQuantized }
        private struct MovementGatherEntry
        {
            public IEntityMovementDataHandler handler;
            public MovementGatherKind kind;
        }
        private readonly Dictionary<uint, MovementGatherEntry> _movementGatherEntries = new Dictionary<uint, MovementGatherEntry>();
        // One player's share of a movement send tick: its MovementPacketJob is scheduled in pass 1 and its packets are sent in pass 2
        private struct MovementPlayerPass
        {
            public long connectionId;
            public BasePlayerCharacterEntity receiver;
            public Vector3 receiverPosition;
            public NativeArray<uint> ids;
            public NativeList<byte> reliablePacket;
            public NativeList<byte> unreliablePackets;
            public NativeList<int> unreliablePacketLengths;
            public NativeArray<int> finalUnreliable;
            public JobHandle handle;
            public int prefixStart;
            public int prefixCount;
            public int quantizedStart;
            public int quantizedCount;
        }
        private readonly List<MovementPlayerPass> _movementPasses = new List<MovementPlayerPass>();
        // States the non-quantized handlers write on the main thread, replayed first by each receiver's job
        private readonly List<MovementPrefixRecord> _movementPrefixRecords = new List<MovementPrefixRecord>();
        private readonly NetDataWriter _movementPrefixWriter = new NetDataWriter(true, 1024);
        // Each entity's force appliers, written once per tick for the jobs to copy
        private readonly Dictionary<uint, MovementForceRange> _movementForceRanges = new Dictionary<uint, MovementForceRange>();
        private readonly NetDataWriter _movementForceWriter = new NetDataWriter(true, 256);
        [Header("Distance Based Movement Send Rate")]
        [Tooltip("Far entities (compression mode 3) send unreliable movement once every N movement ticks. 1 = every tick")]
        public int farMovementSendEveryNTicks = 6;
        [Tooltip("Mid-range entities (compression mode 4) send unreliable movement once every N movement ticks. 1 = every tick")]
        public int midMovementSendEveryNTicks = 3;
        [Tooltip("Idle entities (same state as the last send, no force appliers) skip unreliable movement sends. 0 = off. Otherwise each idle entity is still resent once every N movement ticks, staggered by object id, so a lost packet heals")]
        public int idleMovementKeepAliveTicks = 20;
        [Tooltip("After an entity's state last changed, send the unchanged state this many more times before going quiet, in case the change packet was lost")]
        public int idleMovementRepeatSends = 2;
        [Tooltip("Server-owned entities (monsters, no owner connection) near the receiver send unreliable movement once every N movement ticks, in place of every tick")]
        public int monsterNearMovementSendEveryNTicks = 2;
        [Tooltip("Server-owned entities at mid range (compression mode 4) send unreliable movement once every N movement ticks, in place of Mid Movement Send Every N Ticks")]
        public int monsterMidMovementSendEveryNTicks = 3;
        [Tooltip("Server-owned entities far away (compression mode 3) send unreliable movement once every N movement ticks, in place of Far Movement Send Every N Ticks")]
        public int monsterFarMovementSendEveryNTicks = 4;
        private uint _movementSendTick;
        // One receiver connection's native buffers, kept across ticks so the send doesn't allocate per player per tick.
        // sentStates is the last unreliable state sent per entity, to detect idle entities; the job clears the packet buffers itself.
        private struct MovementConnectionBuffers
        {
            public NativeHashMap<uint, MovementSentState> sentStates;
            public NativeList<uint> ids;
            public NativeList<byte> reliablePacket;
            public NativeList<byte> unreliablePackets;
            public NativeList<int> unreliablePacketLengths;
            public NativeArray<int> finalUnreliable;

            public static MovementConnectionBuffers Create()
            {
                return new MovementConnectionBuffers
                {
                    sentStates = new NativeHashMap<uint, MovementSentState>(64, Allocator.Persistent),
                    ids = new NativeList<uint>(64, Allocator.Persistent),
                    reliablePacket = new NativeList<byte>(256, Allocator.Persistent),
                    unreliablePackets = new NativeList<byte>(1024, Allocator.Persistent),
                    unreliablePacketLengths = new NativeList<int>(4, Allocator.Persistent),
                    finalUnreliable = new NativeArray<int>(1, Allocator.Persistent),
                };
            }

            public void Dispose()
            {
                if (sentStates.IsCreated)
                    sentStates.Dispose();
                if (ids.IsCreated)
                    ids.Dispose();
                if (reliablePacket.IsCreated)
                    reliablePacket.Dispose();
                if (unreliablePackets.IsCreated)
                    unreliablePackets.Dispose();
                if (unreliablePacketLengths.IsCreated)
                    unreliablePacketLengths.Dispose();
                if (finalUnreliable.IsCreated)
                    finalUnreliable.Dispose();
            }
        }
        // Persistent so the receivers' jobs can read and update them; disposed in DisposeSentMovementStates
        private readonly Dictionary<long, MovementConnectionBuffers> _sentMovementStates = new Dictionary<long, MovementConnectionBuffers>();
        // This tick's shared job inputs, refilled every tick; disposed in DisposeSentMovementStates
        private NativeHashMap<uint, MovementData> _movementSharedData;
        private NativeHashMap<uint, MovementForceRange> _movementSharedForceRanges;
        // This tick's quantized entities with no owner connection, which use the monster send rates
        private NativeHashSet<uint> _movementServerOwnedIds;
        private NativeList<byte> _movementHeaderBytes;
        private NativeList<byte> _movementForceBytes;
        private NativeList<byte> _movementPrefixBytes;
        private NativeList<MovementPrefixRecord> _movementPrefixRecordsNative;
        private readonly List<long> _sentMovementStaleConnections = new List<long>();
        private readonly List<uint> _movementQuantizedObjectIds = new List<uint>();

        protected override void Awake()
        {
            Singleton = this;
            doNotEnterGameOnConnect = false;
            doNotReadyOnSceneLoaded = true;
            doNotDestroyOnSceneChanges = true;
            LagCompensationManager = gameObject.GetOrAddComponent<ILagCompensationManager, DefaultLagCompensationManager>();
            HitRegistrationManager = gameObject.GetOrAddComponent<IHitRegistrationManager, DefaultHitRegistrationManager>();
            GridManager = gameObject.GetOrAddComponent<IBaseGridManagerComponenent, DefaultGridManagerComponent>();
            _defaultInterestManager = GetComponent<BaseInterestManager>();
            if (_defaultInterestManager == null)
                _defaultInterestManager = gameObject.AddComponent<JobifiedGridSpatialPartitioningAOI>();
            ManagerComponents = GetComponents<BaseGameNetworkManagerComponent>();
            // Setup character hidding condition
            LiteNetLibIdentity.ForceHideFunctions.Add(IsHideEntity);
            base.Awake();
            Assets.onObjectDestroy.AddListener(OnHideEntityCacheObjectDestroy);
        }

        protected override void OnServerUpdate(LogicUpdater updater)
        {
            base.OnServerUpdate(updater);

            s_mkMoveSendAll.Begin();
            if (DefaultGridManagerComponent.Instance.IsDisabled)
                SendServerEntityMovementState(ServerTimestamp);
            else
                SendServerEntityMovementStateJob(ServerTimestamp);
            s_mkMoveSendAll.End();
        }

        private static readonly Unity.Profiling.ProfilerMarker s_mkMoveSendAll = new Unity.Profiling.ProfilerMarker("Move.SendAll");
        private static readonly Unity.Profiling.ProfilerMarker s_mkMoveGather = new Unity.Profiling.ProfilerMarker("Move.Gather (CreateMovementData)");
        private static readonly Unity.Profiling.ProfilerMarker s_mkMoveSchedule = new Unity.Profiling.ProfilerMarker("Move.JobSchedule (alloc+Schedule)");
        private static readonly Unity.Profiling.ProfilerMarker s_mkMoveJob = new Unity.Profiling.ProfilerMarker("Move.JobWait (Complete)");
        private static readonly Unity.Profiling.ProfilerMarker s_mkMoveResults = new Unity.Profiling.ProfilerMarker("Move.ResultsAndWrite");

        protected override void OnClientUpdate(LogicUpdater updater)
        {
            base.OnClientUpdate(updater);
            SendClientEntityMovmentState(ServerTimestamp);
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            // Remove character hidding condition
            LiteNetLibIdentity.ForceHideFunctions.Remove(IsHideEntity);
            if (Assets != null)
                Assets.onObjectDestroy.RemoveListener(OnHideEntityCacheObjectDestroy);
            _hideEntityCache.Clear();
            DisposeSentMovementStates();
        }

        // The AOI calls IsHideEntity for every player/object pair each pass (44k pairs at 200 players);
        // two TryGetComponent calls per pair cost ~18 ms of a ~36 ms pass, so look each entity up once
        private readonly Dictionary<LiteNetLibIdentity, BaseGameEntity> _hideEntityCache = new Dictionary<LiteNetLibIdentity, BaseGameEntity>();

        private BaseGameEntity GetHideEntity(LiteNetLibIdentity identity)
        {
            if (!_hideEntityCache.TryGetValue(identity, out BaseGameEntity entity))
            {
                identity.TryGetComponent(out entity);
                _hideEntityCache[identity] = entity;
            }
            return entity;
        }

        private void OnHideEntityCacheObjectDestroy(LiteNetLibIdentity identity)
        {
            _hideEntityCache.Remove(identity);
        }

        protected bool IsHideEntity(LiteNetLibIdentity mustHideThis, LiteNetLibIdentity fromThis)
        {
            BaseGameEntity mustHideThisEntity = GetHideEntity(mustHideThis);
            if (mustHideThisEntity == null)
                return false;
            BaseGameEntity fromThisEntity = GetHideEntity(fromThis);
            if (fromThisEntity == null)
                return false;
            return mustHideThisEntity.IsHideFrom(fromThisEntity);
        }

        protected override void Update()
        {
            // Network messages will be handled before update game entities (in base.Update())
            base.Update();
            float tempDeltaTime = Time.unscaledDeltaTime;
            if (IsServer)
            {
                _updateOnlineCharactersCountDown -= tempDeltaTime;
                if (_updateOnlineCharactersCountDown <= 0f)
                {
                    _updateOnlineCharactersCountDown = UPDATE_ONLINE_CHARACTER_DURATION;
                    UpdateOnlineCharacters();
                }
                _updateTimeOfDayCountDown -= tempDeltaTime;
                if (_updateTimeOfDayCountDown <= 0f)
                {
                    _updateTimeOfDayCountDown = UPDATE_TIME_OF_DAY_DURATION;
                    SendTimeOfDay();
                }
            }

            // Update game entity, it may update entities movement
            if (IsNetworkActive)
            {
                // Update day-night time on both client and server. It will sync from server some time to make sure that clients time of day won't very difference
                CurrentGameInstance.DayNightTimeUpdater.UpdateTimeOfDay(tempDeltaTime);
            }
        }

        protected override void RegisterMessages()
        {
            base.RegisterMessages();
            RegisterHandlerMessages();
            RegisterRequestToServer<EmptyMessage, EmptyMessage>(GameNetworkingConsts.SafeDisconnect, HandleSafeDisconnectRequest, HandleSafeDisconnectResponse);
            // Keeping `RegisterClientMessages` and `RegisterServerMessages` for backward compatibility, can use any of below dev extension methods
            this.InvokeInstanceDevExtMethods("RegisterClientMessages");
            this.InvokeInstanceDevExtMethods("RegisterServerMessages");
            this.InvokeInstanceDevExtMethods("RegisterMessages");
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.RegisterMessages(this);
            }
        }

        protected virtual void Clean()
        {
            CleanHandlers();
            // Other components
            HitRegistrationManager.ClearData();
            MapInfo = null;
            proceedingGuildIds.Clear();
            proceedingPartyIds.Clear();
            proceedingConnectionIds.Clear();
            _serverReadyToInstantiateObjectsStates.Clear();
            _clientReadyToInstantiateObjectsStates.Clear();
            _enterGameRequestResponseMessages.Clear();
            _clientReadyRequestResponseMessages.Clear();
            _entityMovementDataHandlers.Clear();
            _isServerReadyToInstantiateObjects = false;
            _isClientReadyToInstantiateObjects = false;
            _isServerReadyToInstantiatePlayers = false;
            GameInstance.JoinedParty = null;
            GameInstance.JoinedGuild = null;
            PoolSystem.Clear();
            ClientBankActions.Clean();
            ClientCharacterActions.Clean();
            ClientFriendActions.Clean();
            ClientGenericActions.Clean();
            ClientGuildActions.Clean();
            ClientInventoryActions.Clean();
            ClientMailActions.Clean();
            ClientPartyActions.Clean();
            ClientStorageActions.Clean();
            // Extensions
            this.InvokeInstanceDevExtMethods("Clean");
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.Clean(this);
            }
        }

        public override bool StartServer()
        {
            InitPrefabs();
            return base.StartServer();
        }

        public override void OnStartServer()
        {
            SetServerHandlersRef();
            this.InvokeInstanceDevExtMethods("OnStartServer");
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.OnStartServer(this);
            }
            CurrentGameInstance.DayNightTimeUpdater.InitTimeOfDay(this);
            base.OnStartServer();

            //Populate Grid for AOI system
            GridManager.SetupDynamicGrid();
        }

        public override void OnStopServer()
        {
            this.InvokeInstanceDevExtMethods("OnStopServer");
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.OnStopServer(this);
            }
            Clean();
            DisposeSentMovementStates();
            base.OnStopServer();
        }

        public override bool StartClient(string networkAddress, int networkPort)
        {
            // Server will call init prefabs function too, so don't call it again
            if (!IsServer)
                InitPrefabs();
            return base.StartClient(networkAddress, networkPort);
        }

        public override void OnStartClient(LiteNetLibClient client)
        {
            // Each stop cleans the client actions, the chat history's handler with them
            UIChatHistory.Subscribe();
            SetClientHandlersRef();
            this.InvokeInstanceDevExtMethods("OnStartClient", client);
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.OnStartClient(this, client);
            }
            base.OnStartClient(client);

            //Populate Grid for AOI system
            GridManager.SetupDynamicGrid();
        }

        public override void OnStopClient()
        {
            this.InvokeInstanceDevExtMethods("OnStopClient");
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.OnStopClient(this);
            }
            ClientGenericActions.ClientStopped();
            if (!IsServer)
                Clean();
            base.OnStopClient();
        }

        public override void OnClientConnected()
        {
            this.InvokeInstanceDevExtMethods("OnClientConnected");
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.OnClientConnected(this);
            }
            ClientGenericActions.ClientConnected();
            base.OnClientConnected();
        }

        public override void OnClientDisconnected(DisconnectReason reason, SocketError socketError, byte[] data)
        {
            UITextKeys message = UITextKeys.NONE;
            if (data != null && data.Length > 0)
            {
                NetDataReader reader = new NetDataReader(data);
                message = (UITextKeys)reader.GetPackedUShort();
            }
            UISceneGlobal.Singleton.ShowDisconnectDialog(reason, socketError, message, "OnClientDisconnected");
            this.InvokeInstanceDevExtMethods("OnClientDisconnected", reason, socketError, data);
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.OnClientDisconnected(this, reason, socketError, data);
            }
            ClientGenericActions.ClientDisconnected(reason, socketError, message);
        }

        public override void OnPeerConnected(long connectionId)
        {
            if (IsTemporarilyClose)
            {
                KickClient(connectionId, UITextKeys.UI_ERROR_SERVER_CLOSE);
                return;
            }
            this.InvokeInstanceDevExtMethods("OnPeerConnected", connectionId);
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.OnPeerConnected(this, connectionId);
            }
            base.OnPeerConnected(connectionId);
        }

        public override void OnPeerDisconnected(long connectionId, DisconnectReason reason, SocketError socketError)
        {
            this.InvokeInstanceDevExtMethods("OnPeerDisconnected", connectionId, reason, socketError);
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.OnPeerDisconnected(this, connectionId, reason, socketError);
            }
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.UpdateClientReadyToInstantiateObjectsStates(this, _clientReadyToInstantiateObjectsStates);
            }
            base.OnPeerDisconnected(connectionId, reason, socketError);
        }

        public override void SendClientEnterGame()
        {
            if (!IsClientConnected)
                return;
            this.InvokeInstanceDevExtMethods("SendClientEnterGame");
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.SendClientEnterGame(this);
            }
            base.SendClientEnterGame();
        }

        public override void SendClientReady()
        {
            if (!IsClientConnected)
                return;
            this.InvokeInstanceDevExtMethods("SendClientReady");
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.SendClientReady(this);
            }
            base.SendClientReady();
        }

        public override void SendClientNotReady()
        {
            if (!IsClientConnected)
                return;
            this.InvokeInstanceDevExtMethods("SendClientNotReady");
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.SendClientNotReady(this);
            }
            base.SendClientNotReady();
        }

        protected override void WriteExtraEnterGameResponse(uint requestId, long connectionId, EnterGameRequestMessage request, AckResponseCode responseCode, NetDataWriter writer)
        {
            if (!_enterGameRequestResponseMessages.TryRemove(requestId, out UITextKeys responseMessage))
                responseMessage = UITextKeys.NONE;
            writer.PutPackedUShort((ushort)responseMessage);
            if (responseMessage == UITextKeys.NONE)
            {
                WriteServerInfo(writer);
                WriteMapInfo(writer);
                WriteTimeOfDay(writer);
            }
        }

        protected override void ReadExtraEnterGameResponse(AckResponseCode responseCode, EnterGameResponseMessage response, NetDataReader reader)
        {
            UITextKeys responseMessage = (UITextKeys)reader.GetPackedUShort();
            if (responseMessage == UITextKeys.NONE)
            {
                ReadServerInfo(reader);
                ReadMapInfo(reader);
                ReadTimeOfDay(reader);
                return;
            }
            UISceneGlobal.Singleton.ShowDisconnectDialog(DisconnectReason.ConnectionRejected, SocketError.Success, responseMessage, "ReadExtraEnterGameResponse");
            StopClient();
        }

        protected override void WriteExtraClientReadyResponse(uint requestId, long connectionId, AckResponseCode responseCode, NetDataWriter writer)
        {
            if (!_clientReadyRequestResponseMessages.TryRemove(requestId, out UITextKeys responseMessage))
                responseMessage = UITextKeys.NONE;
            writer.PutPackedUShort((ushort)responseMessage);
        }

        protected override void ReadExtraClientReadyResponse(AckResponseCode responseCode, EmptyMessage response, NetDataReader reader)
        {
            UITextKeys responseMessage = (UITextKeys)reader.GetPackedUShort();
            if (responseMessage == UITextKeys.NONE)
                return;
            UISceneGlobal.Singleton.ShowDisconnectDialog(DisconnectReason.ConnectionRejected, SocketError.Success, responseMessage, "ReadExtraClientReadyResponse");
            StopClient();
        }

        protected virtual void UpdateOnlineCharacter(BasePlayerCharacterEntity playerCharacterEntity)
        {
            ServerCharacterHandlers.MarkOnlineCharacter(playerCharacterEntity.Id);
        }

        protected virtual void UpdateOnlineCharacters()
        {
            _updatingPartyMembers.Clear();
            _updatingGuildMembers.Clear();

            PartyData tempParty;
            GuildData tempGuild;
            foreach (BasePlayerCharacterEntity playerCharacter in ServerUserHandlers.GetPlayerCharacters())
            {
                if (playerCharacter == null)
                    continue;

                UpdateOnlineCharacter(playerCharacter);

                if (playerCharacter.PartyId > 0 && ServerPartyHandlers.TryGetParty(playerCharacter.PartyId, out tempParty) && tempParty != null)
                {
                    tempParty.UpdateMember(playerCharacter);
                    _updatingPartyMembers[playerCharacter.ConnectionId] = tempParty;
                }

                if (playerCharacter.GuildId > 0 && ServerGuildHandlers.TryGetGuild(playerCharacter.GuildId, out tempGuild) && tempGuild != null)
                {
                    tempGuild.UpdateMember(playerCharacter);
                    _updatingGuildMembers[playerCharacter.ConnectionId] = tempGuild;
                }
            }

            // Only members whose data changed are sent; a member who wasn't a recipient last time gets the full list
            _socialMemberSendPass++;
            if (_socialMemberSendPass % PARTY_MEMBER_SEND_EVERY_UPDATES == 0)
                SendChangedSocialMembers(_updatingPartyMembers, _partyMemberSendStates, false);
            if (_socialMemberSendPass % GUILD_MEMBER_SEND_EVERY_UPDATES == 0)
                SendChangedSocialMembers(_updatingGuildMembers, _guildMemberSendStates, true);
        }

        // Party HP bars are on screen in combat, so party members are sent every 2nd update (2 s)
        public const int PARTY_MEMBER_SEND_EVERY_UPDATES = 2;
        // Guild lists can be large and aren't on screen in combat, so they are sent every 3rd update (3 s)
        public const int GUILD_MEMBER_SEND_EVERY_UPDATES = 3;

        private class SocialMemberSendState
        {
            public int Pass;
            // Hash of each member's serialized data as last sent
            public readonly Dictionary<string, ulong> SentHashes = new Dictionary<string, ulong>();
            public readonly List<SocialCharacterData> Members = new List<SocialCharacterData>();
            public readonly List<SocialCharacterData> ChangedMembers = new List<SocialCharacterData>();
            public HashSet<long> Recipients = new HashSet<long>();
            public HashSet<long> NextRecipients = new HashSet<long>();
        }

        private int _socialMemberSendPass;
        private readonly Dictionary<long, PartyData> _updatingPartyMembers = new Dictionary<long, PartyData>();
        private readonly Dictionary<long, GuildData> _updatingGuildMembers = new Dictionary<long, GuildData>();
        private readonly Dictionary<int, SocialMemberSendState> _partyMemberSendStates = new Dictionary<int, SocialMemberSendState>();
        private readonly Dictionary<int, SocialMemberSendState> _guildMemberSendStates = new Dictionary<int, SocialMemberSendState>();
        private readonly NetDataWriter _socialMemberHashWriter = new NetDataWriter();
        private readonly List<string> _socialMemberRemovedIds = new List<string>();
        private readonly List<int> _socialGroupRemovedIds = new List<int>();

        private void SendChangedSocialMembers<TGroup>(Dictionary<long, TGroup> groupsByConnectionId, Dictionary<int, SocialMemberSendState> states, bool isGuild)
            where TGroup : SocialGroupData
        {
            foreach (KeyValuePair<long, TGroup> kv in groupsByConnectionId)
            {
                TGroup group = kv.Value;
                if (!states.TryGetValue(group.id, out SocialMemberSendState state))
                {
                    state = new SocialMemberSendState();
                    states.Add(group.id, state);
                }
                if (state.Pass != _socialMemberSendPass)
                {
                    // First recipient in this group this pass: work out which members changed
                    state.Pass = _socialMemberSendPass;
                    state.Members.Clear();
                    state.ChangedMembers.Clear();
                    state.NextRecipients.Clear();
                    foreach (SocialCharacterData member in group.members.Values)
                    {
                        state.Members.Add(member);
                        ulong hash = HashSocialMember(member);
                        if (!state.SentHashes.TryGetValue(member.id, out ulong sentHash) || sentHash != hash)
                        {
                            state.SentHashes[member.id] = hash;
                            state.ChangedMembers.Add(member);
                        }
                    }
                    _socialMemberRemovedIds.Clear();
                    foreach (string memberId in state.SentHashes.Keys)
                    {
                        if (!group.IsMember(memberId))
                            _socialMemberRemovedIds.Add(memberId);
                    }
                    foreach (string memberId in _socialMemberRemovedIds)
                        state.SentHashes.Remove(memberId);
                }
                state.NextRecipients.Add(kv.Key);
                List<SocialCharacterData> sending = state.Recipients.Contains(kv.Key) ? state.ChangedMembers : state.Members;
                if (sending.Count == 0)
                    continue;
                // One packet per recipient for the whole group
                if (isGuild)
                    ServerGameMessageHandlers.SendUpdateGuildMembers(kv.Key, group.id, sending);
                else
                    ServerGameMessageHandlers.SendUpdatePartyMembers(kv.Key, group.id, sending);
            }

            // Groups without an online member here are forgotten; the rest remember this pass's recipients
            _socialGroupRemovedIds.Clear();
            foreach (KeyValuePair<int, SocialMemberSendState> kv in states)
            {
                SocialMemberSendState state = kv.Value;
                if (state.Pass != _socialMemberSendPass)
                {
                    _socialGroupRemovedIds.Add(kv.Key);
                    continue;
                }
                (state.Recipients, state.NextRecipients) = (state.NextRecipients, state.Recipients);
            }
            foreach (int groupId in _socialGroupRemovedIds)
                states.Remove(groupId);
        }

        protected ulong HashSocialMember(SocialCharacterData member)
        {
            // Hash of exactly what goes on the wire: equal hash means the client would get the same data
            _socialMemberHashWriter.Reset();
            member.Serialize(_socialMemberHashWriter);
            byte[] data = _socialMemberHashWriter.Data;
            ulong hash = 14695981039346656037UL; // FNV-1a 64
            for (int i = 0; i < _socialMemberHashWriter.Length; ++i)
            {
                hash ^= data[i];
                hash *= 1099511628211UL;
            }
            return hash;
        }

        protected virtual void HandleWarpAtClient(MessageHandlerData messageHandler)
        {
            ClientGenericActions.ClientWarp();
        }

        protected virtual void HandleChatAtClient(MessageHandlerData messageHandler)
        {
            ClientGenericActions.ClientReceiveChatMessage(messageHandler.ReadMessage<ChatMessage>());
        }

        protected void HandleUpdateDayNightTimeAtClient(MessageHandlerData messageHandler)
        {
            // Don't set time of day again at server
            if (IsServer)
                return;
            UpdateTimeOfDayMessage message = messageHandler.ReadMessage<UpdateTimeOfDayMessage>();
            CurrentGameInstance.DayNightTimeUpdater.SetTimeOfDay(message.timeOfDay);
        }

        protected void HandleUpdateMapInfoAtClient(MessageHandlerData messageHandler)
        {
            // Don't set map info again at server
            if (IsServer)
                return;
            UpdateMapInfoMessage message = messageHandler.ReadMessage<UpdateMapInfoMessage>();
            SetMapInfo(message.mapName);
            if (MapInfo == null)
            {
                Logging.LogError(LogTag, $"Cannot find map info: {message.mapName}, it will create new map info to use, it can affect players' experience.");
                MapInfo = ScriptableObject.CreateInstance<MapInfo>();
                MapInfo.Id = message.mapName;
                return;
            }
            if (!MapInfo.GetType().FullName.Equals(message.className))
            {
                Logging.LogError(LogTag, $"Invalid map info expect: {message.className}, found {MapInfo.GetType().FullName}, it can affect players' experience.");
                return;
            }
            MapInfo.Deserialize(messageHandler.Reader);
            this.InvokeInstanceDevExtMethods("ReadMapInfoExtra", messageHandler.Reader);
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.ReadMapInfoExtra(this, messageHandler.Reader);
            }
        }

        public const int CHAT_MAX_MESSAGE_LENGTH = 256;

        /// <summary>
        /// Overwrite client-controlled chat fields with server-known values. Returns false if message must be dropped.
        /// </summary>
        protected bool SanitizeClientChatMessage(ref ChatMessage message, IPlayerCharacterData playerCharacter)
        {
            if (string.IsNullOrEmpty(message.message) || message.message.Length > CHAT_MAX_MESSAGE_LENGTH)
                return false;
            if (message.channel == ChatChannel.System)
            {
                // Only GMs can announce; identity is trustworthy here because it came from the connection
                if (!(playerCharacter is BasePlayerCharacterEntity entity) || entity.UserLevel <= 0)
                    return false;
            }
            message.senderId = playerCharacter.Id;
            message.senderUserId = playerCharacter.UserId;
            message.senderName = playerCharacter.CharacterName;
            if (message.channel == ChatChannel.Party)
                message.channelId = playerCharacter.PartyId;
            else if (message.channel == ChatChannel.Guild)
                message.channelId = playerCharacter.GuildId;
            return true;
        }

        protected virtual void HandleChatAtServer(MessageHandlerData messageHandler)
        {
            ChatMessage message = messageHandler.ReadMessage<ChatMessage>().FillChannelId();
            // sendByServer is only trusted for server-internal calls (connectionId -1), never from the wire
            message.sendByServer &= messageHandler.ConnectionId < 0;
            // Get character
            IPlayerCharacterData playerCharacter = null;
            if (message.sendByServer)
            {
                if (!string.IsNullOrEmpty(message.senderName))
                    ServerUserHandlers.TryGetPlayerCharacterByName(message.senderName, out playerCharacter);
            }
            else if (!ServerUserHandlers.TryGetPlayerCharacter(messageHandler.ConnectionId, out playerCharacter) ||
                !SanitizeClientChatMessage(ref message, playerCharacter))
            {
                // Sender is resolved by connection, never by client-sent name
                return;
            }
            // Set guild data
            if (playerCharacter != null)
            {
                message.senderId = playerCharacter.Id;
                message.senderUserId = playerCharacter.UserId;
                message.senderName = playerCharacter.CharacterName;
                if (ServerGuildHandlers.TryGetGuild(playerCharacter.GuildId, out GuildData guildData))
                {
                    message.guildId = playerCharacter.GuildId;
                    message.guildName = guildData.guildName;
                }
            }
            // Character muted?
            if (!message.sendByServer && playerCharacter != null)
            {
                if (playerCharacter.IsMuting())
                {
                    if (ServerUserHandlers.TryGetConnectionIdById(playerCharacter.Id, out long connectionId))
                        ServerGameMessageHandlers.SendGameMessage(connectionId, UITextKeys.UI_ERROR_CHAT_MUTED);
                    return;
                }
                if (ServerChatHandlers.ChatTooFast(playerCharacter.Id))
                {
                    ServerChatHandlers.ChatFlooded(playerCharacter.Id);
                    if (ServerUserHandlers.TryGetConnectionIdById(playerCharacter.Id, out long connectionId))
                        ServerGameMessageHandlers.SendGameMessage(connectionId, UITextKeys.UI_ERROR_CHAT_ENTER_TOO_FAST);
                    return;
                }
            }
            if (message.channel != ChatChannel.System || ServerChatHandlers.CanSendSystemAnnounce(message.senderName))
            {
                ServerChatHandlers.OnChatMessage(message);
                ServerLogHandlers.LogEnterChat(message);
            }
        }

        protected void HandleClientEntityStateAtServer(MessageHandlerData messageHandler)
        {
            NetDataReader reader = messageHandler.Reader;
            long peerTimestamp = reader.GetPackedLong();
            uint objectId = reader.GetPackedUInt();
            if (!_entityMovementDataHandlers.TryGetValue(objectId, out IEntityMovementDataHandler dataHandler) || dataHandler.ConnectionId != messageHandler.ConnectionId)
                return;
            dataHandler.ReadClientStateAtServer(peerTimestamp, reader);
        }

        protected void HandleServerEntityStateAtClient(MessageHandlerData messageHandler)
        {
            NetDataReader reader = messageHandler.Reader;
            long peerTimestamp = reader.GetPackedLong();
            int stateCount = reader.GetInt();
            for (int i = 0; i < stateCount; ++i)
            {
                uint objectId = reader.GetPackedUInt();
                int dataLength = (int)reader.GetPackedUInt();
                int positionBeforeRead = reader.Position;
                // Every state resumes at its length (ReadServerEntityState),
                // so a length the packet can't hold leaves nothing after it to trust (a negative one would seek back
                // on every state)
                if (dataLength < 0 || dataLength > reader.AvailableBytes)
                {
                    if (LogWarn) Logging.LogWarning(LogTag, $"Unable to read entity movement states, invalid state length {dataLength}: {objectId}.");
                    return;
                }
                if (!_entityMovementDataHandlers.TryGetValue(objectId, out IEntityMovementDataHandler dataHandler))
                {
                    if (LogWarn) Logging.LogWarning(LogTag, $"Unable to read entity movement state properly, entity movement not found: {objectId}.");
                    reader.SetPosition(positionBeforeRead);
                    reader.SkipBytes(dataLength);
                    continue;
                }

                // Resumes at the state's end after every read, not only after a throw
                if (!ReadServerEntityState(dataHandler, peerTimestamp, reader, dataLength))
                {
                    if (LogWarn) Logging.LogWarning(LogTag, $"Unable to read entity movement state properly, error occurs while reading: {objectId}.");
                }
            }
        }

        /// <summary>
        /// Reads one server state through its handler and always leaves the reader <paramref name="dataLength"/>
        /// bytes after where the state starts, whether the handler read fewer bytes, more, or threw. The reader
        /// used to be re-seeked only after a throw, so a handler that misread its state misread every state
        /// after it. False when the handler threw.
        /// </summary>
        public static bool ReadServerEntityState(IEntityMovementDataHandler dataHandler, long peerTimestamp, NetDataReader reader, int dataLength)
        {
            int positionBeforeRead = reader.Position;
            try
            {
                dataHandler.ReadServerStateAtClient(peerTimestamp, reader);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                reader.SetPosition(positionBeforeRead + dataLength);
            }
        }

        internal void SendClientEntityMovmentState(long writeTimestamp)
        {
            if (IsServer)
                return;
            BaseGameEntity entity = GetSyncTransformEntity(GameInstance.PlayingCharacterEntity);
            if (entity == null)
                return;
            if (!_entityMovementDataHandlers.TryGetValue(entity.ObjectId, out IEntityMovementDataHandler dataHandler))
                return;
            EntityMovementDataBuffers.StateDataWriter.Reset();
            if (!dataHandler.WriteClientState(writeTimestamp, EntityMovementDataBuffers.StateDataWriter, out bool shouldSendReliably))
                return;
            TransportHandler.WritePacket(EntityMovementDataBuffers.StateMessageWriter, GameNetworkingConsts.EntityState);
            EntityMovementDataBuffers.StateMessageWriter.PutPackedLong(writeTimestamp);
            EntityMovementDataBuffers.StateMessageWriter.PutPackedUInt(entity.ObjectId);
            EntityMovementDataBuffers.StateMessageWriter.Put(EntityMovementDataBuffers.StateDataWriter.Data, 0, EntityMovementDataBuffers.StateDataWriter.Length);
            ClientSendMessage(BaseGameEntity.MOVEMENT_DATA_CHANNEL, shouldSendReliably ? DeliveryMethod.ReliableOrdered : DeliveryMethod.Unreliable, EntityMovementDataBuffers.StateMessageWriter);
        }

        private BaseGameEntity GetSyncTransformEntity(BaseGameEntity entity)
        {
            if (entity == null)
                return null;
            IVehicleEntity passengingVehicleEntity;
            do
            {
                passengingVehicleEntity = entity.PassengingVehicleEntity;
                if (passengingVehicleEntity.IsNull())
                {
                    // No passenging vehicle, no changes to syncing entity
                    break;
                }
                if (!passengingVehicleEntity.IsDriver(entity.PassengingVehicleSeatIndex))
                {
                    // Passenging on vehicle, but not a driver, do not sync
                    return null;
                }
                entity = passengingVehicleEntity.Entity;
            } while (true);
            return entity;
        }
        internal void SendServerEntityMovementState(long writeTimestamp)
        {
            NetDataWriter reliableWriter = EntityMovementDataBuffers.ReliablePacketWriter;
            NetDataWriter unreliableWriter = EntityMovementDataBuffers.UnreliablePacketWriter;

            int posBeforeWriteReliableStateCount;
            int reliableStateCount;
            int posBeforeWriteUnreliableStateCount;
            int unreliableStateCount;
            int posAfterWriteUnreliableStateCount;

            int tempLastPosition;

            // One-shot flags reach every player, then are consumed once
            _serverStateFlagsPass.Begin();
            foreach (KeyValuePair<long, LiteNetLibPlayer> playerKvp in Players)
            {
                if (playerKvp.Key == ClientConnectionId)
                    continue;

                LiteNetLibPlayer player = playerKvp.Value;

                // Prepare packets per player: WritePacket resets the shared writers, so each
                // player gets a fresh header and counters instead of accumulating prior players' states.
                TransportHandler.WritePacket(reliableWriter, GameNetworkingConsts.EntityState);
                reliableWriter.PutPackedLong(writeTimestamp);
                posBeforeWriteReliableStateCount = reliableWriter.Length;
                reliableStateCount = 0;
                reliableWriter.Put(reliableStateCount);

                TransportHandler.WritePacket(unreliableWriter, GameNetworkingConsts.EntityState);
                unreliableWriter.PutPackedLong(writeTimestamp);
                posBeforeWriteUnreliableStateCount = unreliableWriter.Length;
                unreliableStateCount = 0;
                unreliableWriter.Put(unreliableStateCount);
                posAfterWriteUnreliableStateCount = unreliableWriter.Length;
                var objectIds = player.GetSubscribingObjectIds();
                while (objectIds.MoveNext())
                {
                    uint objectId = objectIds.Current;
                    if (!_entityMovementDataHandlers.TryGetValue(objectId, out IEntityMovementDataHandler dataHandler))
                        continue;
                    EntityMovementDataBuffers.StateDataWriter.Reset();

                    if (!dataHandler.WriteServerState(writeTimestamp, EntityMovementDataBuffers.StateDataWriter, out bool shouldSendReliably))
                        continue;
                    _serverStateFlagsPass.Record(dataHandler);
                    // Increase data writing counter
                    if (shouldSendReliably)
                    {
                        reliableWriter.PutPackedUInt(objectId);
                        reliableWriter.PutPackedUInt((uint)EntityMovementDataBuffers.StateDataWriter.Length);
                        reliableWriter.Put(EntityMovementDataBuffers.StateDataWriter.Data, 0, EntityMovementDataBuffers.StateDataWriter.Length);
                        reliableStateCount++;
                    }
                    else
                    {
                        tempLastPosition = unreliableWriter.Length;
                        // If packet will too big, send created one then re-create a new packet
                        const byte idAndLengthSize = 8; // Use 2 ints for object ID and state data length
                        if (tempLastPosition + EntityMovementDataBuffers.StateDataWriter.Length + idAndLengthSize >= MAX_UNRELIABLE_PACKET_SIZE)
                        {
                            unreliableWriter.SetPosition(posBeforeWriteUnreliableStateCount);
                            unreliableWriter.Put(unreliableStateCount);
                            unreliableWriter.SetPosition(tempLastPosition);
                            try
                            {
                                ServerSendMessage(player.ConnectionId, BaseGameEntity.MOVEMENT_DATA_CHANNEL, DeliveryMethod.Unreliable, unreliableWriter);
                            }
                            catch (TooBigPacketException)
                            {
                                Logging.LogError(LogTag, $"Too Big Packet {unreliableWriter.Length}");
                            }
                            unreliableStateCount = 0;
                            unreliableWriter.SetPosition(posAfterWriteUnreliableStateCount);
                        }
                        unreliableWriter.PutPackedUInt(objectId);
                        unreliableWriter.PutPackedUInt((uint)EntityMovementDataBuffers.StateDataWriter.Length);
                        unreliableWriter.Put(EntityMovementDataBuffers.StateDataWriter.Data, 0, EntityMovementDataBuffers.StateDataWriter.Length);
                        unreliableStateCount++;
                    }
                }
                // Send reliable data to client
                if (reliableStateCount > 0)
                {
                    tempLastPosition = reliableWriter.Length;
                    reliableWriter.SetPosition(posBeforeWriteReliableStateCount);
                    reliableWriter.Put(reliableStateCount);
                    reliableWriter.SetPosition(tempLastPosition);
                    ServerSendMessage(player.ConnectionId, BaseGameEntity.MOVEMENT_DATA_CHANNEL, DeliveryMethod.ReliableOrdered, reliableWriter);
                }
                // Send unreliable data to client
                if (unreliableStateCount > 0)
                {
                    tempLastPosition = unreliableWriter.Length;
                    unreliableWriter.SetPosition(posBeforeWriteUnreliableStateCount);
                    unreliableWriter.Put(unreliableStateCount);
                    unreliableWriter.SetPosition(tempLastPosition);
                    try
                    {
                        ServerSendMessage(player.ConnectionId, BaseGameEntity.MOVEMENT_DATA_CHANNEL, DeliveryMethod.Unreliable, unreliableWriter);
                    }
                    catch (TooBigPacketException)
                    {
                        Logging.LogError(LogTag, $"Too Big Packet {unreliableWriter.Length}");
                    }
                }
            }
            _serverStateFlagsPass.ConsumeAll();
        }
        private void PruneSentMovementStates()
        {
            if (_sentMovementStates.Count <= Players.Count)
                return;
            _sentMovementStaleConnections.Clear();
            foreach (long id in _sentMovementStates.Keys)
            {
                if (!Players.ContainsKey(id))
                    _sentMovementStaleConnections.Add(id);
            }
            foreach (long id in _sentMovementStaleConnections)
            {
                _sentMovementStates[id].Dispose();
                _sentMovementStates.Remove(id);
            }
        }

        private void DisposeSentMovementStates()
        {
            foreach (MovementConnectionBuffers buffers in _sentMovementStates.Values)
                buffers.Dispose();
            _sentMovementStates.Clear();
            if (_movementSharedData.IsCreated)
                _movementSharedData.Dispose();
            if (_movementSharedForceRanges.IsCreated)
                _movementSharedForceRanges.Dispose();
            if (_movementServerOwnedIds.IsCreated)
                _movementServerOwnedIds.Dispose();
            if (_movementHeaderBytes.IsCreated)
                _movementHeaderBytes.Dispose();
            if (_movementForceBytes.IsCreated)
                _movementForceBytes.Dispose();
            if (_movementPrefixBytes.IsCreated)
                _movementPrefixBytes.Dispose();
            if (_movementPrefixRecordsNative.IsCreated)
                _movementPrefixRecordsNative.Dispose();
        }

        private void EnsureMovementSharedBuffers()
        {
            if (_movementSharedData.IsCreated)
                return;
            _movementSharedData = new NativeHashMap<uint, MovementData>(256, Allocator.Persistent);
            _movementSharedForceRanges = new NativeHashMap<uint, MovementForceRange>(16, Allocator.Persistent);
            _movementServerOwnedIds = new NativeHashSet<uint>(256, Allocator.Persistent);
            _movementHeaderBytes = new NativeList<byte>(16, Allocator.Persistent);
            _movementForceBytes = new NativeList<byte>(256, Allocator.Persistent);
            _movementPrefixBytes = new NativeList<byte>(1024, Allocator.Persistent);
            _movementPrefixRecordsNative = new NativeList<MovementPrefixRecord>(16, Allocator.Persistent);
        }

        internal void SendServerEntityMovementStateJob(long writeTimestamp)
        {
            NetDataWriter reliableWriter = EntityMovementDataBuffers.ReliablePacketWriter;
            NetDataWriter unreliableWriter = EntityMovementDataBuffers.UnreliablePacketWriter;
            NetDataWriter stateDataWriter = EntityMovementDataBuffers.StateDataWriter;

            // Reused across ticks (cleared per player below) so this per-tick path doesn't allocate
            List<uint> subscribingObjectIds = _movementSubscribingObjectIds;
            List<uint> quantizedObjectIds = _movementQuantizedObjectIds;

            // One-shot flags reach every player, then are consumed once
            _serverStateFlagsPass.Begin();
            _movementSendTick++;
            _movementCache.Clear();
            _movementGatherEntries.Clear();
            PruneSentMovementStates();
            List<MovementPlayerPass> passes = _movementPasses;
            passes.Clear();
            quantizedObjectIds.Clear();
            _movementPrefixRecords.Clear();
            _movementPrefixWriter.Reset();
            _movementForceRanges.Clear();
            _movementForceWriter.Reset();
            EnsureMovementSharedBuffers();
            try
            {
                // Pass 1a: gather every player's entities, building each entity's movement data once in _movementCache
                foreach (LiteNetLibPlayer player in Players.Values)
                {
                    // The host's own client shares the server's entities, as in SendServerEntityMovementState
                    if (player.ConnectionId == ClientConnectionId)
                        continue;

                    // The receiver's character picks each entity's compression mode
                    if (!DefaultServerUserHandlers.PlayerCharacters.TryGetValue(player.ConnectionId, out IPlayerCharacterData playerCharacter) ||
                        !(playerCharacter is BasePlayerCharacterEntity receiverEntity))
                        continue;

                    subscribingObjectIds.Clear();
                    var subscribingEnumerator = player.GetSubscribingObjectIds();
                    while (subscribingEnumerator.MoveNext())
                    {
                        subscribingObjectIds.Add(subscribingEnumerator.Current);
                    }

                    MovementPlayerPass pass = new MovementPlayerPass
                    {
                        connectionId = player.ConnectionId,
                        receiver = receiverEntity,
                        receiverPosition = playerCharacter.CurrentPosition,
                        prefixStart = _movementPrefixRecords.Count,
                        quantizedStart = quantizedObjectIds.Count,
                    };

                    s_mkMoveGather.Begin();
                    // Subscribing ids come from a HashSet, so each id appears once
                    foreach (uint objectId in subscribingObjectIds)
                    {
                        if (!_movementGatherEntries.TryGetValue(objectId, out MovementGatherEntry entry))
                            entry = GatherMovementEntity(objectId);
                        if (entry.kind == MovementGatherKind.Skip)
                            continue;
                        IEntityMovementDataHandler dataHandler = entry.handler;

                        if (entry.kind == MovementGatherKind.Quantized)
                        {
                            quantizedObjectIds.Add(objectId);
                            pass.quantizedCount++;
                            continue;
                        }

                        // A handler whose client can't read quantized states (2D and the simple movements) keeps sending
                        // its own format. It is written here on the main thread and its job puts it in the packets first.
                        stateDataWriter.Reset();
                        if (!dataHandler.WriteServerState(writeTimestamp, stateDataWriter, out bool shouldSendReliably))
                            continue;
                        _serverStateFlagsPass.Record(dataHandler);
                        _movementPrefixRecords.Add(new MovementPrefixRecord
                        {
                            objectId = objectId,
                            offset = _movementPrefixWriter.Length,
                            length = stateDataWriter.Length,
                            reliably = shouldSendReliably,
                        });
                        _movementPrefixWriter.Put(stateDataWriter.Data, 0, stateDataWriter.Length);
                        pass.prefixCount++;
                    }
                    s_mkMoveGather.End();
                    passes.Add(pass);
                }

                // Pass 1b: copy this tick's shared inputs to native memory once, then schedule each player's
                // MovementPacketJob without waiting so the packets are built on worker threads
                s_mkMoveSchedule.Begin();
                // Every packet starts with the same message type and timestamp, written once with the real writers
                TransportHandler.WritePacket(reliableWriter, GameNetworkingConsts.EntityState);
                reliableWriter.PutPackedLong(writeTimestamp);
                CopyToNativeList(reliableWriter, _movementHeaderBytes);
                CopyToNativeList(_movementForceWriter, _movementForceBytes);
                CopyToNativeList(_movementPrefixWriter, _movementPrefixBytes);
                _movementPrefixRecordsNative.Clear();
                for (int i = 0; i < _movementPrefixRecords.Count; ++i)
                    _movementPrefixRecordsNative.Add(_movementPrefixRecords[i]);
                _movementSharedForceRanges.Clear();
                foreach (KeyValuePair<uint, MovementForceRange> forceKvp in _movementForceRanges)
                    _movementSharedForceRanges[forceKvp.Key] = forceKvp.Value;
                _movementSharedData.Clear();
                _movementServerOwnedIds.Clear();
                foreach (KeyValuePair<uint, CachedMovement> cachedKvp in _movementCache)
                {
                    _movementSharedData[cachedKvp.Key] = cachedKvp.Value.data;
                    if (_movementGatherEntries.TryGetValue(cachedKvp.Key, out MovementGatherEntry gathered) && gathered.handler.ConnectionId < 0)
                        _movementServerOwnedIds.Add(cachedKvp.Key);
                }
                NativeArray<byte> header = _movementHeaderBytes.AsArray();
                NativeArray<byte> forceBytes = _movementForceBytes.AsArray();
                NativeArray<byte> prefixBytes = _movementPrefixBytes.AsArray();
                NativeArray<MovementPrefixRecord> prefixRecords = _movementPrefixRecordsNative.AsArray();
                GridData gridData = DefaultGridManagerComponent.Instance.GridData;
                for (int p = 0; p < passes.Count; ++p)
                {
                    MovementPlayerPass pass = passes[p];
                    if (!_sentMovementStates.TryGetValue(pass.connectionId, out MovementConnectionBuffers buffers))
                        _sentMovementStates[pass.connectionId] = buffers = MovementConnectionBuffers.Create();
                    buffers.ids.Clear();
                    for (int i = 0; i < pass.quantizedCount; ++i)
                        buffers.ids.Add(quantizedObjectIds[pass.quantizedStart + i]);
                    // The job clears the packet buffers and finalUnreliable before it writes them
                    pass.ids = buffers.ids.AsArray();
                    pass.reliablePacket = buffers.reliablePacket;
                    pass.unreliablePackets = buffers.unreliablePackets;
                    pass.unreliablePacketLengths = buffers.unreliablePacketLengths;
                    pass.finalUnreliable = buffers.finalUnreliable;
                    NativeHashMap<uint, MovementSentState> sentStates = buffers.sentStates;

                    MovementPacketJob job = new MovementPacketJob
                    {
                        header = header,
                        entityData = _movementSharedData,
                        objectIds = pass.ids,
                        forceRanges = _movementSharedForceRanges,
                        forceBytes = forceBytes,
                        prefixRecords = prefixRecords,
                        prefixBytes = prefixBytes,
                        prefixStart = pass.prefixStart,
                        prefixCount = pass.prefixCount,
                        gridData = gridData,
                        receivingPlayerPosition = pass.receiverPosition,
                        sendTick = _movementSendTick,
                        farSendEveryNTicks = farMovementSendEveryNTicks,
                        midSendEveryNTicks = midMovementSendEveryNTicks,
                        serverOwnedIds = _movementServerOwnedIds,
                        monsterNearSendEveryNTicks = monsterNearMovementSendEveryNTicks,
                        monsterMidSendEveryNTicks = monsterMidMovementSendEveryNTicks,
                        monsterFarSendEveryNTicks = monsterFarMovementSendEveryNTicks,
                        idleKeepAliveTicks = idleMovementKeepAliveTicks,
                        idleRepeatSends = idleMovementRepeatSends,
                        maxUnreliablePacketSize = MAX_UNRELIABLE_PACKET_SIZE,
                        modes = pass.receiver.EntityCompressionModes,
                        sentStates = sentStates,
                        reliablePacket = pass.reliablePacket,
                        unreliablePackets = pass.unreliablePackets,
                        unreliablePacketLengths = pass.unreliablePacketLengths,
                        finalUnreliable = pass.finalUnreliable,
                    };
                    pass.handle = job.Schedule();
                    passes[p] = pass;
                }
                s_mkMoveSchedule.End();
                JobHandle.ScheduleBatchedJobs();

                // Pass 2: send each player's packets as its job finishes, in the order the main-thread loop sent them
                for (int p = 0; p < passes.Count; ++p)
                {
                    MovementPlayerPass pass = passes[p];

                    s_mkMoveJob.Begin();
                    pass.handle.Complete();
                    s_mkMoveJob.End();

                    s_mkMoveResults.Begin();
                    int packetCount = pass.unreliablePacketLengths.Length;
                    int splitCount = pass.finalUnreliable[0] == 1 ? packetCount - 1 : packetCount;
                    int packetOffset = 0;
                    for (int i = 0; i < packetCount; ++i)
                    {
                        int length = pass.unreliablePacketLengths[i];
                        // The end-of-tick unreliable packet goes after the reliable one
                        if (i == splitCount)
                            SendMovementPacket(reliableWriter, pass.connectionId, DeliveryMethod.ReliableOrdered, pass.reliablePacket.AsArray());
                        SendMovementPacket(unreliableWriter, pass.connectionId, DeliveryMethod.Unreliable, pass.unreliablePackets.AsArray().GetSubArray(packetOffset, length));
                        packetOffset += length;
                    }
                    if (splitCount == packetCount)
                        SendMovementPacket(reliableWriter, pass.connectionId, DeliveryMethod.ReliableOrdered, pass.reliablePacket.AsArray());
                    s_mkMoveResults.End();
                }
            }
            finally
            {
                // Jobs must finish before the next tick refills their persistent buffers, also when something threw above
                foreach (MovementPlayerPass pass in passes)
                    pass.handle.Complete();
                passes.Clear();
            }
            _serverStateFlagsPass.ConsumeAll();
        }

        // First time an entity is seen this tick: find its handler and, for a quantized one, build its movement data
        // and force appliers once for every receiver
        private MovementGatherEntry GatherMovementEntity(uint objectId)
        {
            MovementGatherEntry entry = new MovementGatherEntry { kind = MovementGatherKind.Skip };
            if (_entityMovementDataHandlers.TryGetValue(objectId, out IEntityMovementDataHandler dataHandler))
            {
                entry.handler = dataHandler;
                if (!(dataHandler is IQuantizedEntityMovementDataHandler quantizedHandler))
                {
                    entry.kind = MovementGatherKind.NonQuantized;
                }
                else if (quantizedHandler.CanWriteQuantizedServerState)
                {
                    entry.kind = MovementGatherKind.Quantized;
                    CachedMovement cached;
                    cached.data = dataHandler.CreateMovementData(out cached.forceAppliers);
                    _movementCache[objectId] = cached;
                    if (cached.forceAppliers != null && cached.forceAppliers.Count > 0)
                    {
                        // Same bytes as the force part of DefaultGridManagerComponent.WriteEntityServerState
                        int forceOffset = _movementForceWriter.Length;
                        _movementForceWriter.PutPackedUInt((uint)cached.forceAppliers.Count);
                        for (int i = 0; i < cached.forceAppliers.Count; ++i)
                            _movementForceWriter.PutValue(cached.forceAppliers[i]);
                        _movementForceRanges[objectId] = new MovementForceRange { offset = forceOffset, length = _movementForceWriter.Length - forceOffset };
                    }
                    _serverStateFlagsPass.Record(dataHandler);
                }
            }
            _movementGatherEntries[objectId] = entry;
            return entry;
        }

        private static void CopyToNativeList(NetDataWriter writer, NativeList<byte> list)
        {
            list.ResizeUninitialized(writer.Length);
            if (writer.Length > 0)
                NativeArray<byte>.Copy(writer.Data, 0, list.AsArray(), 0, writer.Length);
        }

        private void SendMovementPacket(NetDataWriter writer, long connectionId, DeliveryMethod deliveryMethod, NativeArray<byte> packet)
        {
            if (packet.Length == 0)
                return;
            writer.Reset();
            writer.Put(packet.AsReadOnlySpan());
            if (deliveryMethod != DeliveryMethod.Unreliable)
            {
                ServerSendMessage(connectionId, BaseGameEntity.MOVEMENT_DATA_CHANNEL, deliveryMethod, writer);
                return;
            }
            try
            {
                ServerSendMessage(connectionId, BaseGameEntity.MOVEMENT_DATA_CHANNEL, deliveryMethod, writer);
            }
            catch (TooBigPacketException)
            {
                Logging.LogError(LogTag, $"Too Big Packet {writer.Length}");
            }
        }

        public virtual void InitPrefabs()
        {
#if !DISABLE_ADDRESSABLES
            Assets.addressableOfflineScene = null;
#endif
#if !EXCLUDE_PREFAB_REFS || DISABLE_ADDRESSABLES
            Assets.offlineScene = default;
#endif
            if (CurrentGameInstance.GetHomeScene(out SceneField scene
#if !DISABLE_ADDRESSABLES
                , out AssetReferenceScene addressableScene
#endif
                ))
            {
#if !DISABLE_ADDRESSABLES
                Assets.addressableOfflineScene = addressableScene;
#endif
            }
#if !EXCLUDE_PREFAB_REFS || DISABLE_ADDRESSABLES
            else
            {
                Assets.offlineScene = scene;
            }
#endif
            // Prepare networking prefabs
#if !EXCLUDE_PREFAB_REFS || DISABLE_ADDRESSABLES
            Assets.playerPrefab = null;
            HashSet<LiteNetLibIdentity> spawnablePrefabs = new HashSet<LiteNetLibIdentity>(Assets.spawnablePrefabs);
            if (CurrentGameInstance.ItemDropEntityPrefab != null)
                spawnablePrefabs.Add(CurrentGameInstance.ItemDropEntityPrefab.Identity);
            if (CurrentGameInstance.ExpDropEntityPrefab != null)
                spawnablePrefabs.Add(CurrentGameInstance.ExpDropEntityPrefab.Identity);
            if (CurrentGameInstance.GoldDropEntityPrefab != null)
                spawnablePrefabs.Add(CurrentGameInstance.GoldDropEntityPrefab.Identity);
            if (CurrentGameInstance.CurrencyDropEntityPrefab != null)
                spawnablePrefabs.Add(CurrentGameInstance.CurrencyDropEntityPrefab.Identity);
            if (CurrentGameInstance.WarpPortalEntityPrefab != null)
                spawnablePrefabs.Add(CurrentGameInstance.WarpPortalEntityPrefab.Identity);
            if (CurrentGameInstance.PlayerCorpsePrefab != null)
                spawnablePrefabs.Add(CurrentGameInstance.PlayerCorpsePrefab.Identity);
            if (CurrentGameInstance.MonsterCorpsePrefab != null)
                spawnablePrefabs.Add(CurrentGameInstance.MonsterCorpsePrefab.Identity);
            foreach (PlayerCharacterEntityMetaData entry in GameInstance.PlayerCharacterEntityMetaDataList.Values)
            {
                if (entry.EntityPrefab != null)
                    spawnablePrefabs.Add(entry.EntityPrefab.Identity);
            }
            foreach (BasePlayerCharacterEntity entry in GameInstance.PlayerCharacterEntities.Values)
            {
                spawnablePrefabs.Add(entry.Identity);
            }
            foreach (BaseMonsterCharacterEntity entry in GameInstance.MonsterCharacterEntities.Values)
            {
                spawnablePrefabs.Add(entry.Identity);
            }
            foreach (VehicleEntity entry in GameInstance.VehicleEntities.Values)
            {
                spawnablePrefabs.Add(entry.Identity);
            }
            foreach (WarpPortalEntity entry in GameInstance.WarpPortalEntities.Values)
            {
                spawnablePrefabs.Add(entry.Identity);
            }
            foreach (NpcEntity entry in GameInstance.NpcEntities.Values)
            {
                spawnablePrefabs.Add(entry.Identity);
            }
            foreach (BuildingEntity entry in GameInstance.BuildingEntities.Values)
            {
                spawnablePrefabs.Add(entry.Identity);
            }
            foreach (LiteNetLibIdentity identity in GameInstance.OtherNetworkObjectPrefabs.Values)
            {
                spawnablePrefabs.Add(identity);
            }
            Assets.spawnablePrefabs = new LiteNetLibIdentity[spawnablePrefabs.Count];
            spawnablePrefabs.CopyTo(Assets.spawnablePrefabs);
#endif

#if !DISABLE_ADDRESSABLES
            Assets.addressablePlayerPrefab = null;
            HashSet<AssetReferenceLiteNetLibIdentity> addressableSpawnablePrefabs = new HashSet<AssetReferenceLiteNetLibIdentity>(Assets.addressableSpawnablePrefabs);
            if (CurrentGameInstance.AddressableItemDropEntityPrefab.IsDataValid())
                addressableSpawnablePrefabs.Add(CurrentGameInstance.AddressableItemDropEntityPrefab);
            if (CurrentGameInstance.AddressableExpDropEntityPrefab.IsDataValid())
                addressableSpawnablePrefabs.Add(CurrentGameInstance.AddressableExpDropEntityPrefab);
            if (CurrentGameInstance.AddressableGoldDropEntityPrefab.IsDataValid())
                addressableSpawnablePrefabs.Add(CurrentGameInstance.AddressableGoldDropEntityPrefab);
            if (CurrentGameInstance.AddressableCurrencyDropEntityPrefab.IsDataValid())
                addressableSpawnablePrefabs.Add(CurrentGameInstance.AddressableCurrencyDropEntityPrefab);
            if (CurrentGameInstance.AddressableWarpPortalEntityPrefab.IsDataValid())
                addressableSpawnablePrefabs.Add(CurrentGameInstance.AddressableWarpPortalEntityPrefab);
            if (CurrentGameInstance.AddressablePlayerCorpsePrefab.IsDataValid())
                addressableSpawnablePrefabs.Add(CurrentGameInstance.AddressablePlayerCorpsePrefab);
            if (CurrentGameInstance.AddressableMonsterCorpsePrefab.IsDataValid())
                addressableSpawnablePrefabs.Add(CurrentGameInstance.AddressableMonsterCorpsePrefab);
            foreach (PlayerCharacterEntityMetaData entry in GameInstance.PlayerCharacterEntityMetaDataList.Values)
            {
                if (entry.AddressableEntityPrefab.IsDataValid())
                    addressableSpawnablePrefabs.Add(entry.AddressableEntityPrefab);
            }
            foreach (AssetReferenceLiteNetLibBehaviour<BasePlayerCharacterEntity> entry in GameInstance.AddressablePlayerCharacterEntities.Values)
            {
                addressableSpawnablePrefabs.Add(entry);
            }
            foreach (AssetReferenceLiteNetLibBehaviour<BaseMonsterCharacterEntity> entry in GameInstance.AddressableMonsterCharacterEntities.Values)
            {
                addressableSpawnablePrefabs.Add(entry);
            }
            foreach (AssetReferenceLiteNetLibBehaviour<VehicleEntity> entry in GameInstance.AddressableVehicleEntities.Values)
            {
                addressableSpawnablePrefabs.Add(entry);
            }
            foreach (AssetReferenceLiteNetLibBehaviour<WarpPortalEntity> entry in GameInstance.AddressableWarpPortalEntities.Values)
            {
                addressableSpawnablePrefabs.Add(entry);
            }
            foreach (AssetReferenceLiteNetLibBehaviour<NpcEntity> entry in GameInstance.AddressableNpcEntities.Values)
            {
                addressableSpawnablePrefabs.Add(entry);
            }
            foreach (AssetReferenceLiteNetLibBehaviour<BuildingEntity> entry in GameInstance.AddressableBuildingEntities.Values)
            {
                addressableSpawnablePrefabs.Add(entry);
            }
            foreach (AssetReferenceLiteNetLibIdentity identity in GameInstance.AddressableOtherNetworkObjectPrefabs.Values)
            {
                addressableSpawnablePrefabs.Add(identity);
            }
            Assets.addressableSpawnablePrefabs = new AssetReferenceLiteNetLibIdentity[addressableSpawnablePrefabs.Count];
            addressableSpawnablePrefabs.CopyTo(Assets.addressableSpawnablePrefabs);
#endif

            this.InvokeInstanceDevExtMethods("InitPrefabs");
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.InitPrefabs(this);
            }
        }

        public void Quit()
        {
            Application.Quit();
        }

        private void RegisterEntities()
        {
            MonsterSpawnArea[] monsterSpawnAreas = GenericUtils.FindObjects<MonsterSpawnArea>();
            foreach (MonsterSpawnArea monsterSpawnArea in monsterSpawnAreas)
            {
                monsterSpawnArea.RegisterPrefabs();
            }

            HarvestableSpawnArea[] harvestableSpawnAreas = GenericUtils.FindObjects<HarvestableSpawnArea>();
            foreach (HarvestableSpawnArea harvestableSpawnArea in harvestableSpawnAreas)
            {
                harvestableSpawnArea.RegisterPrefabs();
            }

            ItemDropSpawnArea[] itemDropSpawnAreas = GenericUtils.FindObjects<ItemDropSpawnArea>();
            foreach (ItemDropSpawnArea itemDropSpawnArea in itemDropSpawnAreas)
            {
                itemDropSpawnArea.RegisterPrefabs();
            }

            // Register scene entities
#if !EXCLUDE_PREFAB_REFS || DISABLE_ADDRESSABLES
            GameInstance.AddMonsterCharacterEntities(GenericUtils.FindObjects<BaseMonsterCharacterEntity>());
            GameInstance.AddHarvestableEntities(GenericUtils.FindObjects<HarvestableEntity>());
            GameInstance.AddItemDropEntities(GenericUtils.FindObjects<ItemDropEntity>());
#endif

            PoolSystem.Clear();
            System.GC.Collect();
        }

        protected override void HandleEnterGameResponse(ResponseHandlerData responseHandler, AckResponseCode responseCode, EnterGameResponseMessage response)
        {
            base.HandleEnterGameResponse(responseHandler, responseCode, response);
            this.InvokeInstanceDevExtMethods("HandleEnterGameResponse", responseHandler, responseCode, response);
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.HandleEnterGameResponse(this, responseHandler, responseCode, response);
            }
            ClientGenericActions.OnEnterGameResponse(responseCode);
        }

        protected override void HandleClientReadyResponse(ResponseHandlerData responseHandler, AckResponseCode responseCode, EmptyMessage response)
        {
            base.HandleClientReadyResponse(responseHandler, responseCode, response);
            this.InvokeInstanceDevExtMethods("HandleClientReadyResponse", responseHandler, responseCode, response);
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.HandleClientReadyResponse(this, responseHandler, responseCode, response);
            }
            ClientGenericActions.OnClientReadyResponse(responseCode);
            if (responseCode != AckResponseCode.Success)
                OnClientConnectionRefused();
        }

        public override void OnClientConnectionRefused()
        {
            base.OnClientConnectionRefused();
            UISceneGlobal.Singleton.ShowDisconnectDialog(DisconnectReason.ConnectionRejected, SocketError.Success, UITextKeys.NONE, "OnClientConnectionRefused");
        }

        public override void OnClientOnlineSceneLoaded()
        {
            this.InvokeInstanceDevExtMethods("OnClientOnlineSceneLoaded");
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.OnClientOnlineSceneLoaded(this);
            }
            _clientSceneLoadedTime = Time.unscaledTime;
            // Server will register entities later, so don't register entities now
            if (!IsServer)
                RegisterEntities();
            ProceedUntilClientReady().Forget();
        }

        public override void OnServerOnlineSceneLoaded()
        {
            this.InvokeInstanceDevExtMethods("OnServerOnlineSceneLoaded");
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.OnServerOnlineSceneLoaded(this);
            }

            if (InterestManager is JobifiedGridSpatialPartitioningAOI gridAOI)
            {
                gridAOI.PrepareSystem();
                //if (gridAOI.IsSystemReady)
                //    Logging.Log(LogTag, "[AOI] Grid spatial partitioning system initialized successfully.");
                //else
                    Logging.LogWarning(LogTag, "[AOI] Grid AOI system not initialized after PrepareSystem. " +
                        "Running in degraded fallback mode. Add AOIMapBounds to your scene.");
            }
            else if (InterestManager is DefaultInterestManager)
            {
                Logging.LogWarning(LogTag, "[AOI] Using DefaultInterestManager (O(N*M) brute force). " +
                    "This will not scale. Ensure JobifiedGridSpatialPartitioningAOI is configured.");
            }

            _serverSceneLoadedTime = Time.unscaledTime;
            _serverReadyToInstantiateObjectsStates.Clear();
            _isServerReadyToInstantiateObjects = false;
            _isServerReadyToInstantiatePlayers = false;
            SpawnEntities().Forget();
        }

        public override void ServerSceneChange(ServerSceneInfo serverSceneInfo)
        {
            if (!IsServer)
                return;
            _serverReadyToInstantiateObjectsStates.Clear();
            _isServerReadyToInstantiateObjects = false;
            _isServerReadyToInstantiatePlayers = false;
            base.ServerSceneChange(serverSceneInfo);
        }

        protected virtual async UniTaskVoid SpawnEntities()
        {
            do { await UniTask.Delay(100); } while (!IsServerReadyToInstantiateObjects());
            float progress = 0f;
            string sceneName = SceneManager.GetActiveScene().name;
            await UniTask.NextFrame();
            onSpawnEntitiesStart.Invoke(sceneName, false, true, progress);
            await PreSpawnEntities();
            RegisterEntities();
            await UniTask.NextFrame();
            int i;
            LiteNetLibIdentity spawnObj;
            // Spawn Warp Portals
            if (LogInfo)
                Logging.Log(LogTag, "Spawning warp portals");
            if (GameInstance.MapWarpPortals.Count > 0)
            {
                if (GameInstance.MapWarpPortals.TryGetValue(MapInfo.Id, out List<WarpPortal> mapWarpPortals))
                {
                    WarpPortal warpPortal;
                    WarpPortalEntity warpPortalPrefab;
#if !DISABLE_ADDRESSABLES
                    AssetReferenceWarpPortalEntity addressableWarpPortalPrefab;
#endif
                    WarpPortalEntity warpPortalEntity;
                    for (i = 0; i < mapWarpPortals.Count; ++i)
                    {
                        warpPortal = mapWarpPortals[i];
#if !EXCLUDE_PREFAB_REFS || DISABLE_ADDRESSABLES
                        warpPortalPrefab = warpPortal.entityPrefab != null ? warpPortal.entityPrefab : CurrentGameInstance.WarpPortalEntityPrefab;
#else
                        warpPortalPrefab = null;
#endif
#if !DISABLE_ADDRESSABLES
                        addressableWarpPortalPrefab = warpPortal.addressableEntityPrefab.IsDataValid() ? warpPortal.addressableEntityPrefab : CurrentGameInstance.AddressableWarpPortalEntityPrefab;
#endif
                        spawnObj = null;
                        if (warpPortalPrefab != null)
                        {
                            spawnObj = Assets.GetObjectInstance(
                                warpPortalPrefab.Identity.HashAssetId, warpPortal.position,
                                Quaternion.Euler(warpPortal.rotation));
                        }
#if !DISABLE_ADDRESSABLES
                        else if (addressableWarpPortalPrefab.IsDataValid())
                        {
                            spawnObj = Assets.GetObjectInstance(
                                addressableWarpPortalPrefab.HashAssetId, warpPortal.position,
                                Quaternion.Euler(warpPortal.rotation));
                        }
#endif
                        if (spawnObj != null)
                        {
                            warpPortalEntity = spawnObj.GetComponent<WarpPortalEntity>();
                            warpPortalEntity.WarpPortalType = warpPortal.warpPortalType;
                            warpPortalEntity.WarpToMapInfo = warpPortal.warpToMapInfo;
                            warpPortalEntity.WarpToPosition = warpPortal.warpToPosition;
                            warpPortalEntity.WarpOverrideRotation = warpPortal.warpOverrideRotation;
                            warpPortalEntity.WarpToRotation = warpPortal.warpToRotation;
                            warpPortalEntity.WarpPointsByCondition = warpPortal.warpPointsByCondition;
                            Assets.NetworkSpawn(spawnObj);
                        }
                        await UniTask.NextFrame();
                        progress = 0f + ((float)i / (float)mapWarpPortals.Count * 0.25f);
                        onSpawnEntitiesProgress.Invoke(sceneName, false, true, progress);
                    }
                }
            }
            await UniTask.NextFrame();
            progress = 0.25f;
            onSpawnEntitiesProgress.Invoke(sceneName, false, true, progress);
            // Spawn Npcs
            if (LogInfo)
                Logging.Log(LogTag, "Spawning NPCs");
            if (GameInstance.MapNpcs.Count > 0)
            {
                if (GameInstance.MapNpcs.TryGetValue(MapInfo.Id, out List<Npc> mapNpcs))
                {
                    Npc npc;
                    NpcEntity npcPrefab;
#if !DISABLE_ADDRESSABLES
                    AssetReferenceNpcEntity addressableNpcPrefab;
#endif
                    NpcEntity npcEntity;
                    for (i = 0; i < mapNpcs.Count; ++i)
                    {
                        npc = mapNpcs[i];
#if !EXCLUDE_PREFAB_REFS || DISABLE_ADDRESSABLES
                        npcPrefab = npc.entityPrefab;
#else
                        npcPrefab = null;
#endif
#if !DISABLE_ADDRESSABLES
                        addressableNpcPrefab = npc.addressableEntityPrefab;
#endif
                        spawnObj = null;
                        if (npcPrefab != null)
                        {
                            spawnObj = Assets.GetObjectInstance(
                                npcPrefab.Identity.HashAssetId, npc.position,
                                Quaternion.Euler(npc.rotation));
                        }
#if !DISABLE_ADDRESSABLES
                        else if (addressableNpcPrefab.IsDataValid())
                        {
                            spawnObj = Assets.GetObjectInstance(
                                addressableNpcPrefab.HashAssetId, npc.position,
                                Quaternion.Euler(npc.rotation));
                        }
#endif
                        if (spawnObj != null)
                        {
                            npcEntity = spawnObj.GetComponent<NpcEntity>();
                            npcEntity.Title = npc.title;
                            npcEntity.StartDialog = npc.startDialog;
                            npcEntity.Graph = npc.graph;
                            Assets.NetworkSpawn(spawnObj);
                        }
                        await UniTask.NextFrame();
                        progress = 0.25f + ((float)i / (float)mapNpcs.Count * 0.25f);
                        onSpawnEntitiesProgress.Invoke(sceneName, false, true, progress);
                    }
                }
            }
            await UniTask.NextFrame();
            progress = 0.5f;
            onSpawnEntitiesProgress.Invoke(sceneName, false, true, progress);
            // Spawn entities
            if (LogInfo)
                Logging.Log(LogTag, "Spawning entities");
            List<GameSpawnArea> gameSpawnAreas = GenericUtils.GetComponentsFromAllLoadedScenes<GameSpawnArea>(false);
            for (i = 0; i < gameSpawnAreas.Count; ++i)
            {
                gameSpawnAreas[i].SpawnFirstTime();
                await UniTask.NextFrame();
                progress = 0.5f + ((float)i / (float)gameSpawnAreas.Count * 0.5f);
                onSpawnEntitiesProgress.Invoke(sceneName, false, true, progress);
            }
            await UniTask.NextFrame();
            progress = 1f;
            onSpawnEntitiesProgress.Invoke(sceneName, false, true, progress);
            // If it's server (not host) spawn simple camera controller
            if (!IsClient && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
            {
                if (LogInfo)
                    Logging.Log(LogTag, "Spawning server character");
                Vector3 startPosition = MapInfo != null ? MapInfo.StartPosition : Vector3.zero;
                if (GameInstance.Singleton.serverCharacterPrefab != null)
                {
                    Instantiate(GameInstance.Singleton.serverCharacterPrefab, startPosition, Quaternion.identity);
                }
                else
                {
                    GameObject serverCharacter = new GameObject("_SERVER_CHARACTER");
                    serverCharacter.AddComponent<ServerCharacter>();
                    serverCharacter.AddComponent<Camera>();
                    serverCharacter.tag = "MainCamera";
                }
            }
            await UniTask.NextFrame();
            // Entities were spawned
            progress = 1f;
            onSpawnEntitiesFinish.Invoke(sceneName, false, true, progress);
            await PostSpawnEntities();
            _isServerReadyToInstantiatePlayers = true;
        }

        protected virtual UniTask PreSpawnEntities()
        {
            return UniTask.CompletedTask;
        }

        protected virtual UniTask PostSpawnEntities()
        {
            return UniTask.CompletedTask;
        }

        public bool IsServerReadyToInstantiateObjects()
        {
            if (!_isServerReadyToInstantiateObjects)
            {
                _serverReadyToInstantiateObjectsStates[INSTANTIATES_OBJECTS_DELAY_STATE_KEY] = Time.unscaledTime - _serverSceneLoadedTime >= INSTANTIATES_OBJECTS_DELAY;
                // NOTE: Make it works with old version 
                this.InvokeInstanceDevExtMethods("UpdateReadyToInstantiateObjectsStates", _serverReadyToInstantiateObjectsStates);
                this.InvokeInstanceDevExtMethods("UpdateServerReadyToInstantiateObjectsStates", _serverReadyToInstantiateObjectsStates);
                foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
                {
                    component.UpdateReadyToInstantiateObjectsStates(this, _serverReadyToInstantiateObjectsStates);
                    component.UpdateServerReadyToInstantiateObjectsStates(this, _serverReadyToInstantiateObjectsStates);
                }
                foreach (bool value in _serverReadyToInstantiateObjectsStates.Values)
                {
                    if (!value)
                        return false;
                }
                _isServerReadyToInstantiateObjects = true;
            }
            return true;
        }

        protected virtual async UniTaskVoid ProceedUntilClientReady()
        {
            do
            {
                await UniTask.Delay(100);
            }
            while (!IsClientReadyToInstantiateObjects());
            SendClientReady();
        }

        public bool IsClientReadyToInstantiateObjects()
        {
            if (!_isClientReadyToInstantiateObjects)
            {
                _clientReadyToInstantiateObjectsStates[INSTANTIATES_OBJECTS_DELAY_STATE_KEY] = Time.unscaledTime - _clientSceneLoadedTime >= INSTANTIATES_OBJECTS_DELAY;
                this.InvokeInstanceDevExtMethods("UpdateClientReadyToInstantiateObjectsStates", _clientReadyToInstantiateObjectsStates);
                foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
                {
                    component.UpdateClientReadyToInstantiateObjectsStates(this, _clientReadyToInstantiateObjectsStates);
                }
                foreach (bool value in _clientReadyToInstantiateObjectsStates.Values)
                {
                    if (!value)
                        return false;
                }
                _isClientReadyToInstantiateObjects = true;
            }
            return true;
        }

        public virtual void RegisterPlayerCharacter(long connectionId, BasePlayerCharacterEntity playerCharacter)
        {
            bool success = ServerUserHandlers.AddPlayerCharacter(connectionId, playerCharacter);
            if (success)
            {
                ServerLogHandlers.LogEnterGame(playerCharacter);
                onRegisterCharacter?.Invoke(connectionId, playerCharacter);
            }
        }

        public virtual void UnregisterPlayerCharacter(long connectionId)
        {
            ServerStorageHandlers.CloseAllStorages(connectionId);
            bool success = ServerUserHandlers.RemovePlayerCharacter(connectionId, out string characterId, out string userId);
            if (success)
            {
                ServerLogHandlers.LogExitGame(characterId, userId);
                onUnregisterCharacter?.Invoke(connectionId, characterId, userId);
            }
        }

        public virtual void UnregisterPlayerCharacterById(string characterId)
        {
            if (ServerUserHandlers.TryGetConnectionIdById(characterId, out long connectionId))
                UnregisterPlayerCharacter(connectionId);
        }

        public virtual void UnregisterPlayerCharacterByUserId(string userId)
        {
            if (ServerUserHandlers.TryGetConnectionIdByUserId(userId, out long connectionId))
                UnregisterPlayerCharacter(connectionId);
        }

        public virtual void RegisterUserIdAndAccessToken(long connectionId, string userId, string accessToken)
        {
            bool success = ServerUserHandlers.AddUserId(connectionId, userId);
            if (success)
            {
                ServerUserHandlers.AddAccessToken(connectionId, accessToken);
                onRegisterUser?.Invoke(connectionId, userId);
            }
        }

        public virtual void UnregisterUserIdAndAccessToken(long connectionId)
        {
            bool success = ServerUserHandlers.RemoveUserId(connectionId, out string userId);
            if (success)
            {
                ServerUserHandlers.RemoveAccessToken(connectionId, out _);
                onUnregisterUser?.Invoke(connectionId, userId);
            }
        }

        public virtual void UnregisterUserIdAndAccessTokenById(string characterId)
        {
            if (ServerUserHandlers.TryGetConnectionIdById(characterId, out long connectionId))
                UnregisterUserIdAndAccessToken(connectionId);
        }

        public virtual void UnregisterUserIdAndAccessTokenByUserId(string userId)
        {
            if (ServerUserHandlers.TryGetConnectionIdByUserId(userId, out long connectionId))
                UnregisterUserIdAndAccessToken(connectionId);
        }

        public virtual async UniTask<BuildingEntity> CreateBuildingEntity(BuildingSaveData saveData, bool initialize)
        {
            await UniTask.Yield();
            LiteNetLibIdentity spawnObj;
#if !DISABLE_ADDRESSABLES
            if (GameInstance.AddressableBuildingEntities.TryGetValue(saveData.EntityId, out AssetReferenceLiteNetLibBehaviour<BuildingEntity> addressablePrefab))
            {
                spawnObj = Assets.GetObjectInstance(
                    addressablePrefab.HashAssetId,
                    saveData.Position, Quaternion.Euler(saveData.Rotation));
            }
#else
            if (false) { }
#endif
#if !EXCLUDE_PREFAB_REFS || DISABLE_ADDRESSABLES
            else if (GameInstance.BuildingEntities.TryGetValue(saveData.EntityId, out BuildingEntity prefab))
            {
                spawnObj = Assets.GetObjectInstance(
                    prefab.Identity.HashAssetId,
                    saveData.Position, Quaternion.Euler(saveData.Rotation));
            }
#endif
            else
            {
                return null;
            }

            if (spawnObj == null)
            {
                return null;
            }

            BuildingEntity buildingEntity = spawnObj.GetComponent<BuildingEntity>();
            buildingEntity.Id = saveData.Id;
            buildingEntity.ParentId = saveData.ParentId;
            buildingEntity.CurrentHp = saveData.CurrentHp;
            buildingEntity.RemainsLifeTime = saveData.RemainsLifeTime;
            buildingEntity.IsLocked = saveData.IsLocked;
            buildingEntity.LockPassword = saveData.LockPassword;
            buildingEntity.CreatorId = saveData.CreatorId;
            buildingEntity.CreatorName = saveData.CreatorName;
            buildingEntity.ExtraData = saveData.ExtraData;
            Assets.NetworkSpawn(spawnObj);
            ServerBuildingHandlers.AddBuilding(buildingEntity.Id, buildingEntity);
            buildingEntity.CallRpcOnBuildingConstruct();
            return buildingEntity;
        }

        public virtual async UniTask DestroyBuildingEntity(string id, bool isSceneObject)
        {
            await UniTask.Yield();
            if (!isSceneObject)
                ServerBuildingHandlers.RemoveBuilding(id);
        }

        public void SetMapInfo(string mapName)
        {
            if (!GameInstance.MapInfos.TryGetValue(mapName, out BaseMapInfo mapInfo))
            {
                MapInfo = null;
                return;
            }
            SetMapInfo(mapInfo);
        }

        public void SetMapInfo(BaseMapInfo mapInfo)
        {
            if (mapInfo == null)
                return;
            MapInfo = mapInfo;
            SendMapInfo();
        }

        public void SendMapInfo()
        {
            if (!IsServer)
                return;
            foreach (long connectionId in Server.ConnectionIds)
            {
                SendMapInfo(connectionId);
            }
        }

        public void SendMapInfo(long connectionId)
        {
            if (!IsServer || MapInfo == null)
                return;
            ServerSendPacket(connectionId, 0, DeliveryMethod.ReliableOrdered, GameNetworkingConsts.UpdateMapInfo, WriteMapInfo);
        }

        public void WriteMapInfo(NetDataWriter writer)
        {
            writer.Put(new UpdateMapInfoMessage()
            {
                mapName = MapInfo.Id,
                className = MapInfo.GetType().FullName,
            });
            MapInfo.Serialize(writer);
            this.InvokeInstanceDevExtMethods("WriteMapInfoExtra", writer);
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.WriteMapInfoExtra(this, writer);
            }
        }

        public void ReadMapInfo(NetDataReader reader)
        {
            UpdateMapInfoMessage message = reader.Get<UpdateMapInfoMessage>();
            SetMapInfo(message.mapName);
            if (MapInfo == null)
            {
                Logging.LogError(LogTag, $"Cannot find map info: {message.mapName}, it will create new map info to use, it can affect players' experience.");
                MapInfo = ScriptableObject.CreateInstance<MapInfo>();
                MapInfo.Id = message.mapName;
                return;
            }
            if (!MapInfo.GetType().FullName.Equals(message.className))
            {
                Logging.LogError(LogTag, $"Invalid map info expect: {message.className}, found {MapInfo.GetType().FullName}, it can affect players' experience.");
                return;
            }
            MapInfo.Deserialize(reader);
            this.InvokeInstanceDevExtMethods("ReadMapInfoExtra", reader);
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.ReadMapInfoExtra(this, reader);
            }
        }

        public void SendTimeOfDay()
        {
            if (!IsServer)
                return;
            foreach (long connectionId in Server.ConnectionIds)
            {
                SendTimeOfDay(connectionId);
            }
        }

        public void SendTimeOfDay(long connectionId)
        {
            if (!IsServer)
                return;
            ServerSendPacket(connectionId, 0, DeliveryMethod.Unreliable, GameNetworkingConsts.UpdateTimeOfDay, WriteTimeOfDay);
        }

        public void WriteTimeOfDay(NetDataWriter writer)
        {
            writer.Put(new UpdateTimeOfDayMessage()
            {
                timeOfDay = CurrentGameInstance.DayNightTimeUpdater.TimeOfDay,
            });
        }

        public void ReadTimeOfDay(NetDataReader reader)
        {
            UpdateTimeOfDayMessage message = reader.Get<UpdateTimeOfDayMessage>();
            CurrentGameInstance.DayNightTimeUpdater.SetTimeOfDay(message.timeOfDay);
        }

        public void SendServerInfo()
        {
            if (!IsServer)
                return;
            foreach (long connectionId in Server.ConnectionIds)
            {
                SendServerInfo(connectionId);
            }
        }

        public void SendServerInfo(long connectionId)
        {
            if (!IsServer)
                return;
            ServerSendPacket(connectionId, 0, DeliveryMethod.ReliableOrdered, GameNetworkingConsts.UpdateServerInfo, WriteServerInfo);
        }

        public void WriteServerInfo(NetDataWriter writer)
        {
            writer.Put(new UpdateServerInfoMessage()
            {
                channelId = ChannelId,
                channelTitle = ChannelTitle,
                channelDescription = ChannelDescription,
            });
        }

        public void ReadServerInfo(NetDataReader reader)
        {
            UpdateServerInfoMessage message = reader.Get<UpdateServerInfoMessage>();
            ChannelId = message.channelId;
            ChannelTitle = message.channelTitle;
            ChannelDescription = message.channelDescription;
        }

        public void ServerSendSystemAnnounce(string message)
        {
            if (!IsServer)
                return;
            s_Writer.Reset();
            s_Writer.Put(new ChatMessage()
            {
                channel = ChatChannel.System,
                senderName = CHAT_SYSTEM_ANNOUNCER_SENDER,
                message = message,
                sendByServer = true,
            });
            HandleChatAtServer(new MessageHandlerData(GameNetworkingConsts.Chat, Server, -1, new NetDataReader(s_Writer.Data, 0, s_Writer.Length)));
        }

        public void ServerSendLocalMessage(string sender, string message)
        {
            if (!IsServer)
                return;
            s_Writer.Reset();
            s_Writer.Put(new ChatMessage()
            {
                channel = ChatChannel.Local,
                senderName = sender,
                message = message,
                sendByServer = true,
            });
            HandleChatAtServer(new MessageHandlerData(GameNetworkingConsts.Chat, Server, -1, new NetDataReader(s_Writer.Data, 0, s_Writer.Length)));
        }

        public async void KickClient(long connectionId, UITextKeys message)
        {
            if (!IsServer)
                return;
            s_Writer.Reset();
            s_Writer.PutPackedUShort((ushort)message);
            if (!await KickClient(connectionId, s_Writer.CopyData()))
            {
                // Force remove client data
                Logging.LogWarning(LogTag, $"Unable to kick client, Force removing client data for connectionId: {connectionId}");
                UnregisterPlayerCharacter(connectionId);
                UnregisterUserIdAndAccessToken(connectionId);
            }
        }

        public virtual async UniTask<AsyncResponseData<EmptyMessage>> SendClientSafeDisconnect()
        {
            this.InvokeInstanceDevExtMethods("SendClientSafeDisconnect");
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.SendClientSafeDisconnect(this);
            }
            return await ClientSendRequestAsync<EmptyMessage, EmptyMessage>(GameNetworkingConsts.SafeDisconnect, EmptyMessage.Value);
        }

        protected virtual UniTaskVoid HandleSafeDisconnectRequest(
            RequestHandlerData requestHandler, EmptyMessage request,
            RequestProceedResultDelegate<EmptyMessage> result)
        {
            result.InvokeSuccess(EmptyMessage.Value);
            return default;
        }

        protected virtual void HandleSafeDisconnectResponse(
            ResponseHandlerData responseHandler,
            AckResponseCode responseCode,
            EmptyMessage response)
        {
            this.InvokeInstanceDevExtMethods("HandleSafeDisconnectResponse", responseHandler, responseCode, response);
            foreach (BaseGameNetworkManagerComponent component in ManagerComponents)
            {
                component.HandleSafeDisconnectResponse(this, responseHandler, responseCode, response);
            }
        }
    }
}
