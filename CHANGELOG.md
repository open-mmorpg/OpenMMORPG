# Changelog

What changed in each release of Open MMORPG, newest first. To update, use
**Tools > Open MMORPG > Update > Check for Updates**, or import the new package over your project.

## 1.9.1 (2026-12-31)

Includes everything from 1.9.0, which has the same code without this changelog. The messages
between servers and clients are the same as in 1.8.3. Rebuild your servers for the guild, cash and
bank fixes, with the .NET hosts if you run them, and your clients for the controller fixes. The
project settings and the HDRP content are unchanged.

- **Start from a blank project.** **Tools > Open MMORPG > Create Blank Project** makes the least a
  new game needs in a folder of its own, `Assets/MyGame`: an empty map, one placeholder character, a
  title screen, and a bag, menu and settings. It runs in singleplayer, on a LAN and as an MMO with
  its own accounts and servers, and uses nothing from the demo, so you can delete `Demo`.
- **Build Map Server** (**Tools > Open MMORPG > Build**) builds the program that hosts the maps of
  your own game's MMO version. The demo keeps its own command.
- **The updater can merge your edits with a release's changes.** For code and plain text you edited
  that the release also changed, **Check for Updates** now offers **Merge**, chosen when the two
  don't conflict. **Keep Mine** and **Overwrite** are still there, and **Compare** shows both
  versions in your diff tool. Files with conflicts are kept as they are and listed after the
  update, with what you need to merge them by hand. Scenes, prefabs and other assets are not merged.
- **Changes a kept file missed are offered again.** The updater forgot that a file you kept was
  based on an older release, so later updates no longer showed what it lacked. It is now recorded
  in `ProjectSettings/OpenMMORPGKitEdits.json`: commit that file with your project.
- **Compile errors no longer block an update.** An addon that needs a newer kit could break the
  project, and the errors then stopped the kit update that would have fixed them. The window warns
  instead, and errors from before the update are no longer blamed on it.
- **The updater knows about addons.** It lists the installed ones that have a newer version, and
  when the project doesn't compile afterwards it names the addons with errors and offers to open
  the Addon Manager, besides restoring the backup.
- **The Addon Manager says what an addon needs before installing it:** a newer kit or Unity, another
  product such as UMA, or a scripting define. It keeps working while the project has compile
  errors, and downloads an addon before removing the installed version, so a failed download
  changes nothing.
- **Guilds can't be bought with cash or gold the account doesn't have.** On an MMO server the price
  was checked against what the map server remembered, and taken after the guild was created. Cash
  could go below zero when another character of the account had spent it, or when several requests
  were sent at once, and a character could pay for several guilds. The price is now taken first, in
  the database for cash and account gold. It is given back if the guild can't be created.
- **Cash can't go below zero.** The database refuses to take more cash than the account has, as it
  already did for gold. Adding cash always works, also for accounts that are below zero.
- **Gold and cash changes through the database web API with SQLite are answered correctly.** Requests
  handled at the same moment could get each other's answer.
- **Fixed: a bank deposit could lose the player's gold.** When the request to the database broke
  with an exception, the map server treated the deposit as done: the gold was gone and the bank
  showed 0. The player now gets the gold and the fee back, for the player and the guild bank.
- **The default and shooter controllers draw sheathed weapons before a fight.** Characters refuse
  attacks, skills and skill items while their weapons are sheathed, and only the demo's own
  controller took them out, so nobody could fight in the demo with `PlayerCharacterController` or
  `ShooterPlayerCharacterController`. Both now draw first, then attack or cast when the weapon is in
  the hand. Nothing is drawn on a ladder, under water with `SheathWhileUnderWater`, or in a seat
  that allows neither attacks nor skills.
- **The shooter controller's mouse buttons work with the Input System only.** It reads "Fire1" and
  "Fire2", which only the legacy Input Manager has. "Fire1", "Fire2" and "Fire3" are now read from
  the left, right and middle mouse buttons when no input action, legacy button or key setting has
  that name.
- **Fixed: a short charge with the shooter controller lost the shot.** A charge released sooner
  than `globalActionDelay` never ended. It is now held for at least that long.
- **Fixed: the project didn't compile with Android, iOS or WebGL as the build target.** One of the
  kit's tests used server code, which those targets leave out.
- **Demo: what you ask for while the weapons are away is no longer lost.** A skill item, such as the
  scroll of mending, draws the weapon and is then used, and a tap of the Attack key with no enemy
  near draws and swings once. On a ladder the weapons stay away, so the character can't attack there.

For custom code:

- `BaseGameplayRule.DecreaseCurrenciesWhenCreateGuild` now returns `UniTask<bool>`: false when the
  price can't be paid, with nothing taken. If you override it, change the return type, wait for
  `ChangeUserCashAsync` instead of calling `ChangeUserCash`, and override
  `ReturnCurrenciesWhenCreateGuildFailed` to give the same price back.
- `SocialSystemSetting.DecreaseCreateGuildResource` returns `UniTask<bool>` too, and fills a list with
  the items it took, for `ReturnCreateGuildResource`.
- A custom `IServerUserHandlers` needs the new `ChangeUserGoldAsync` and `ChangeUserCashAsync`. They
  tell whether the amount was changed.
- `IDatabaseClient.ChangeCashAsync` returns an error, with -1 as the cash, when the account doesn't
  have the amount to take. A custom `IDatabase` should return -1 from `ChangeCash` in that case.
- Controllers based on `PlayerCharacterController` or `ShooterPlayerCharacterController` now draw
  sheathed weapons on their own. Override `PrepareWeapons()` if something else draws them, or
  `CanPrepareWeapons()` to say when not to.

For addon authors:

- `requires` in an addon's `package.json` states what it needs. The format is in
  `Tools/Editor/AddonManager/README.md`.
- The Addon Manager is now in its own assembly, `OpenMMORPG.AddonManager.Editor`. Scripts without an
  assembly definition still see it; editor assemblies that use it need a reference.

## 1.8.3 (2026-12-30)

Includes everything from 1.8.1, whose release is no longer available, and 1.8.2, which is the same
kit without this changelog. The messages between servers and clients are the same as in 1.8.0.
Rebuild your servers to get the new log details, and your clients if you use Addressables. The
project settings, the demo and the HDRP content are unchanged.

- **A failed Addressables download no longer leaves the loading screen waiting forever.** A catalog
  update never completed when a catalog failed to download, and the remote config, catalog and
  bundle requests had no timeout. They now time out. A failed step is tried again twice, then the
  download screen shows a message and tries every 10 seconds, or shows a retry button if you assign
  one. The last downloaded remote config is used when the server can't be reached, which never
  worked. A game that has everything cached still starts offline. Only projects that use
  Addressables are affected: the project settings archive turns them off with
  `DISABLE_ADDRESSABLES`.
- **Client effects work in the Editor on the Dedicated Server build target.** Impact, projectile and
  weapon launch effects, weapon sounds, dropped item models and client-only scenes were compiled
  out when playing in the Editor on that target. Builds are unchanged.
- **Dropping an equipped weapon checks the weapon set.** The client compared the item index with the
  number of weapon sets, so a set the character doesn't have threw an error, and a valid drop could
  be refused. The kit's equipment UI always sends index 0, so this only shows with other UI or code.
- **Server logs say more.** Items that players drop on the ground are logged. Refining, repairing,
  and buying from or selling to an NPC log the gold, and moving an item into or out of storage logs
  which item it was.
- **Export Character Creation Data As Json** no longer fails when the Game Instance has no default
  weapon item and a character starts without a weapon.
- Loading game data in the Editor after play mode no longer calls into the destroyed
  `MMOServerInstance`.

For custom code:

- A custom `IServerLogHandlers` needs the new `LogDropItem` method, and a `CharacterItem` parameter
  at the end of `LogMoveItemFromStorage` and `LogMoveItemToStorage`.
- `UIAddressableAssetDownloadManager.buttonRetry` is the optional retry button. The timeouts and
  retry counts are under **Failure Handling** on the same component. A bundle group's own timeout
  and retry count are kept.
- `ClusterServer.MapUsersByUserId` and `MapUserConnectionIds` give read-only access to the online
  characters and their connections.
- The line of sight check uses `PhysicFunctions.colliderResolver`, for addons that keep copies of
  colliders in other physics scenes.

## 1.8.0 (2026-12-14)

Rebuild your servers and clients, and the database web API if you run it. The messages between
servers and clients are the same as in 1.7.2. The project settings archive changed: see incremental
garbage collection below. The demo and the HDRP content are unchanged.

- **A partial save no longer empties a character's lists.** Since 1.7.0 a map server's periodic
  save holds only the lists it is saving, but the database server took every save for the whole
  character. After a save of the position alone, the database server's cached character had no
  items, skills or quests until those were next saved. A character read from the cache in
  between, as after a map server crash, loaded that way and was saved that way. A save of the
  items that was still waiting when a save of the position joined it wrote an empty inventory,
  until the next save of the items wrote it back. The database server now merges each save into
  the character it has. It also no longer sets the cache again after a waiting save is written,
  which could put an older character over a newer one.
- **The server takes a client's sync state only for what that client may change.** It applied any
  state a client sent, so a modified client could write another player's fields, and fields and
  lists only the server should write. It now reads a client's state only for objects that
  connection owns, and there only for `ClientMulticast` fields. Play is unchanged: every field the
  kit's clients write is on the player's own character.
- **A client built after a server build has its shaders.** A client built by script from an editor
  left on the server build profile, as **Build Demo Map Server** leaves it, lost every shader
  variant and rendered solid magenta. A server built by script from an editor on the client
  profile kept them all. `ShadersStripping` went by `UNITY_SERVER`, which says how the editor's
  scripts were last compiled. It now reads what is being built from the build report.

**The map server does less work and sends less.** Measured on development server builds with 48
bot clients on one machine:

- **Aim and look positions go to other clients 5 times a second**, not on every tick. They were
  about 40% of what a map server sends, which went from 1,720–1,734 to 1,007–1,015 kB/s in a
  crowd and from 1,113–1,174 to 676–714 kB/s in combat. The server still has every change,
  attacks and skills still send their aim with the trigger, and pitch, sheathing and the target
  are sent as before.
- **State sync** keeps each changed element once with its object, not once for each subscriber,
  and skips an element with nothing to send before it looks at the subscribers. The state-sync
  step went from 1.08–2.51 to 0.46–0.52 ms a frame. The packets are the same.
- **`SetLayerFollowGameObject`**, which is on every piece of equipment and every model effect,
  set its layers on every frame. It now sets them when something that decides them changed. On
  the map server it went from 2.6 to 0.23 ms a frame. Clients run it too.
- **Incremental garbage collection is on in the project settings archive.** A collection stopped
  the map server for a whole frame. In combat, the frame a collection finishes in went from about
  70 ms to 12–15 ms, and the worst frame of a run from 122–142 ms to about 50 ms. It costs about
  a quarter more collections and about 30 MB more memory on the map server. A project that
  already imported the settings keeps its own value. To change it, import the archive again from
  **Tools > Open MMORPG > Install > Import Project Settings**, or tick **Use incremental GC** in
  Player Settings.

For custom code:

- On a client, another character's `AimPosition` and `LookPosition` change up to 5 times a
  second, not 20. A script that shows them should read `SmoothedAimPosition` and
  `SmoothedLookPosition`, which move from each value to the next and run up to 0.2 s behind. The
  interval is `BaseCharacterEntity.AIM_AND_LOOK_RELAY_INTERVAL`.
- `LiteNetLibSyncField.serverSendInterval` is the shortest time in seconds between two updates of
  a field that the server sends to clients. The server still takes every change from the field's
  owner, and a change after a quiet time goes out at once. `0`, the default, sends as before.
- A sync field a client writes must be `ClientMulticast` and on an object that client owns. The
  server refuses anything else, drops the rest of that message and logs a warning.
- `SetLayerFollowGameObject` leaves a layer that other code gives a child until something that
  decides the layers changes. `Refresh()` sets them again at once.
- An `UpdateCharacterReq` holds only the lists its `State` flags. `State.MergeSavedParts` puts
  the other lists back from the character you have, and `CloneSavedParts` makes the partial copy.

## 1.7.2 (2026-12-08)

Includes everything from 1.7.0, whose release is no longer available. Coming from 1.6.9, rebuild
your servers and clients together: see 1.7.0. Project settings, the demo and the HDRP content are
unchanged.

- **The inventory's gold entry stays current.** With `showRepresentGold` on, buying from or
  selling to an NPC with the inventory open left the gold entry at the old amount until the
  inventory was reopened. The list is now rebuilt when gold, EXP or currencies change, for each
  `showRepresent*` option that is on.
- **Simple movement sends states that change in place.** Crouching or crawling in place, or
  landing without moving, didn't reach other players until the character moved or turned, and a
  character that stopped could keep the state it had while moving. Both Simple movement types now
  send a change to either movement state on the next tick.
- **Recoil keeps its impulse on slow frames.** `FollowCameraControls` returned the recoil target
  towards zero before the camera followed it, so on a slow frame most of a new impulse was lost,
  and the follow used `Time.fixedDeltaTime` at any frame rate. Both now decay with the frame's
  time, so recoil may feel slightly different at the frame rate you are used to.
- **Mobile joysticks in one toggle group** no longer turn each other on and off until the stack
  overflows. Un-toggling a joystick that had been dragged into its toggle range turned it on
  again.
- **Warmed shader variant collections stay loaded.** The download manager released each one
  straight after warming it, which could unload the shaders it had just compiled, so the first
  draw compiled them again.

For custom code:

- `LiteNetLibTransform.MarkExtraDataChanged()` makes the next tick send the transform's
  `onWriteSyncBuffer` data when it hasn't moved.

## 1.7.0 (2026-12-06)

Rebuild your servers and clients together. The buff and cooldown timers, look and aim updates,
and party and guild member updates send different messages, so a 1.7 server and an older client
don't work together. Project settings, the demo and the HDRP content are unchanged.

**The map server does about a third less work a frame.** With 48 players in view of each other,
its main thread went from 13.6 to 9.1 ms a frame with everyone walking, from 15.6 to 10.3 ms in
combat, and from 13.4 to 7.7 ms with everyone standing still. The server process uses 20–37% less
CPU and makes 82–90% less garbage, so garbage collection stalls are rare: with 48 players walking,
frames over budget went from 8.4 a minute to 0.2. Bandwidth to each client is roughly halved while
players move, and falls 95% when they stand still. These are release builds with 48 bot clients on
one machine.

- **State sync** checks each changed element only against its subscribers, registers changes in
  constant time and serializes each change once per pass. RPCs to `All` go to the subscribers and
  the owner only, serialized once.
- **Movement** is built once per entity a tick, and each receiver's packets are built in a Burst
  job. Far and mid-range entities send less often (`farMovementSendEveryNTicks`,
  `midMovementSendEveryNTicks`), idle ones stop sending apart from a keep-alive, and monsters send
  unreliable movement every 2nd, 3rd or 4th tick by distance (`monsterNearMovementSendEveryNTicks`
  and the mid and far fields). Look, aim and pitch
  changes too small to see are not sent.
- **Area of interest** runs all queries of a pass in one parallel Burst job, and the hide check
  looks up each entity once.
- **Party and guild updates** send only the members that changed, in one packet per group. Party
  members go out every 2 s and guild members every 3 s. A map server sends a player to the cluster
  only when their data changed, or every 3 s.
- **Buff and skill cooldown timers** count down locally on the server and clients, and sync every
  10 s. A removal is sent at once, and only the server's removal ends a buff on the client.
- **On a dedicated server**, character animation updates at most 15 times a second, set by
  `GameInstance.serverAnimationUpdateRate`. Idle grounded characters skip
  `CharacterController.Move`, with a real move every 0.5 s. Hosts and clients are unchanged.
- The once-a-second baseline sync, interest management and online-character update run on separate
  ticks. Received packets are recycled after their handlers run.
- **Remote characters move more smoothly.** They are interpolated from a buffer of server states,
  with a delay sized from each one's send rate. They are drawn further behind the server than
  before: about 130–140 ms for nearby players, up from 70–80 ms, and more for distant ones.
- **Saves keep changes made while they run.** A change to a character or building made while its
  save was running was lost. It is now saved on the next pass. A save copies only the parts of a
  character it writes, once.
- `[DevExtMethods("ClearData")]` hooks run from `GameInstance.ClearData()`. They never ran, so
  CashShop's gacha data, for example, wasn't cleared.
- **The wall check when interacting works.** `DefaultGameplayRule.CanInteractEntity` cast its ray
  from the character to itself, so walls never blocked anything. It now uses the activation line of
  sight check, as the server does. Changing a workbench's crafting queue from behind a wall now
  shows "too far".
- With `DISABLE_ADDRESSABLES`, a fresh install on Unity 6.0 no longer warns CS1998 in
  `PlayableCharacterAnimation.cs`.

For custom code:

- Received packets are recycled once their handlers return, so a message handler must read its
  packet before its first `await`.
- Physics queries run in the querying object's physics scene. `PhysicFunctions.colliderResolver` and
  the `onSetup` hooks on buff and damage entities let an addon map colliders and entities between
  scenes. Without such an addon, nothing changes.
- The batched party and guild member update has a default implementation, so custom message
  handlers still compile.
- `CharacterControllerEntityMovement.onControllerReenabled` is raised when a character's controller
  is enabled again.

## 1.6.9 (2026-12-04)

Includes everything from 1.6.0 to 1.6.8. The 1.6.8 release was withdrawn to add this changelog,
and 1.6.9 is the same kit with it. Rebuild your servers and clients. On HDRP, reinstall the HDRP
content from **Tools > Open MMORPG > Install > Render Pipeline Content**: several HDRP scripts and
the `01Home-Singleplayer` scene changed.

**Unity 6.0 LTS is now the oldest supported version** (it was 6000.3). The kit's own code compiles
with no errors and no obsolete or analyzer warnings from Unity 6.0 to 6.7, and on Unity 7.0 alpha,
under URP and HDRP.

- **Saves have a new format.** Singleplayer and LAN games save with the kit's own network
  serialisers instead of `BinaryFormatter`, which Unity 7 doesn't have. A save goes through a
  temporary file, so a crash mid-save keeps the old one, and a save from a build with other
  serialisation defines is refused with a message instead of misread. Unity 6 still reads old
  saves and converts them at the next save. Unity 7 skips them with a warning. Older versions of
  the kit can't read the new saves.
- **The project settings archive changed.** `DynamicsManager.asset` is re-saved in a format Unity
  6.7 reads without a warning, and `ProjectSettings.asset` no longer has Android Round and Legacy
  icons, which 6.7 doesn't support. Importing the archive again is optional, and it replaces the
  files you tick.

Newer Unity versions:

- **Unity 7 compiles the kit.** Besides the saves, the server-only database code is kept out of
  Unity, and LiteNetLib's upstream project file moved to `Upstream~`, so Unity 7 no longer builds
  it. If a project was opened in Unity 7 with an earlier version, delete
  `Assets/OpenMMORPG/ThirdParty/LiteNetLibManager/Plugins/LiteNetLib/obj`.
- **Statics on Unity 6.7.** Every kit type with static fields is marked `[AutoStaticsCleanup]` or
  `[NoAutoStaticsCleanup]`, so Play mode works with domain reload off, 6.7's default for new
  projects, and the UAL0010 and UAL0013 warnings are gone. Editors before 6.5 get stand-ins that
  do nothing. The bundled UniTask, ZString and LiteNetLib keep their statics.
- **No import warnings from the kit's files** from Unity 6.4 to 7.0:
  - 84 demo models used Unity's legacy external materials, which logged hundreds of warnings. They
    now remap the same materials.
  - The two prop shaders say `FallBack Off`. A shader with both `UsePass` and a fallback warns on
    import.
  - Five xNode textures and `OwningCharacterAudioListener.prefab` are re-saved in a newer format.
  - ZString's nullable and ref-safety warnings on Unity 7 are switched off in its `csc.rsp`.
- **Unity's analyzer warnings** from 6.5 on are cleared from the kit's code. Checks for
  `UNITY_EDITOR || DEVELOPMENT_BUILD` are now `DEBUG`.
- **Demo builds on 6.7** no longer warn about Read/Write or pre-baked collision. The demo's
  collider, skinned and terrain detail meshes and its detail textures are readable, and its
  collider models pre-bake triangle collision. Clients using the demo models keep about 20 MB more
  mesh data in memory. Servers keep what they did.
- **Import Project Settings keeps the render pipeline.** On Unity 7 the archive's Quality levels
  left a new URP project on the Built-in pipeline, and a demo server build then listed billions of
  shader variants. The import now makes the project's pipeline the Graphics default when that
  happens, and the Welcome window offers the demo's pipeline when URP is installed but unused.
- **Build Demo Map Server** checks for a render pipeline first, and a cancelled or failed build no
  longer starts a second one.
- **The Render Pipeline Content window** recognises the URP content after Unity 6.7 or 7 upgrades
  its materials. It used to open by itself and say the content wasn't installed.
- **A UI shown before its `Awake` stays shown.** Unity 7 runs `Awake` in another order, and the
  singleplayer home screen came up empty.
- On Unity 7 the editor no longer accepts self-signed certificates for `wss://`.

Demo:

- **A title screen** opens both home scenes, with Play, Settings and Quit. Quit is hidden in web
  builds. The Exit buttons on the server list, register and character list screens are now Back
  buttons that return to the title.
- **The kit offers to add the demo's scenes to the scene list Play uses**: from the Welcome
  window, when Play is pressed in a demo scene, and from
  **Tools > Open MMORPG > Demo > Add Demo Scenes to Scene List**. Before, playing
  `00Init-Singleplayer` in a new project stopped with "couldn't be loaded". A scene that won't load
  is now logged instead of throwing.
- **Missing tags and layers are reported** in the Welcome window, when Play is pressed in a demo
  scene, and after the settings import. Before, Play logged hundreds of "Tag: ... is not defined"
  errors.
- **The Shadows setting works** under URP and HDRP. It set `QualitySettings.shadows`, which only
  the Built-in pipeline reads. On Unity 7, URP's shadow distance and cascades are set through a
  `ShadowsVolumeOverride`.
- `00Init` no longer logs a false "did not prove that it has this deployment's `serverSecret`"
  error at start. Requests to the database now wait for the proof.
- Chat history keeps recording after a game is left or the client disconnects.
- The Kit Updater announces and selects only official releases, not pre-releases.

For custom code:

- `ShadowsSetting` has its own enum in place of `ShadowQuality`, with the same values.
- `UIMinimapRenderer._markersPool` is keyed by `RectTransform`.
- `ClientConfig` is `[Serializable]`, so a `ClientConfigData` asset can hold a config.

## 1.5.3 (2026-12-01)

Rebuild your servers and clients. Project settings, the demo and the HDRP content are unchanged.

Most of these are memory that grew for as long as a server ran. They were found by running the demo
servers for hours under bot clients.

- **Guild storage works after its first use.** Nothing released the database's reservation of a
  guild's storage, so every later request for it was refused. The map server asked again at once,
  for ever, and kept each request in memory. Each update now releases the storage, and one that
  stays reserved is refused after 30 tries with the "another guild member is using the storage"
  message.
- **The database cache forgets what nobody uses.** A character, an account's list of characters or
  a player's storage that nothing reads or writes for `cacheIdleSeconds` is removed, and read from
  the database again when it is asked for. The default is 1800 seconds, and `0` keeps everything.
  It is a field on the Database Network Manager, a `serverConfig.json` key and the
  `-cacheIdleSeconds` argument. The database web API has `CacheIdleSeconds` in `appsettings.json`.
- **Map servers forget what nobody in the map uses.** A player's storage goes when they leave. A
  guild's storage goes when none of its members is in the map. A party or guild goes when nobody in
  the map belongs to it, where before it was reloaded every few minutes until the server stopped.
  Each is loaded again when it is needed. Opening a guild's storage now reads it from the database
  first, so the first open in a map shows what is in it.
- **Action animations** no longer leave a playable in the character's animation graph for every
  attack, skill or hit. This was on the server and on every client that could see the character.
- Material copies made for body parts are destroyed with the model.
- Servers let go of the following when they are no longer needed:
  - the hit validations and damage records of attackers that have left
  - chat flood stats that no longer matter
  - day-old "last online" marks
  - the last attacker held by a pooled missile or damage area
- The grid interest manager no longer loses its native result lists when a pass throws or runs twice
  before `LateUpdate`.
- A user could stay marked as logged in with no connection. This happened when a second user signed
  in on the same connection, or a login finished after its connection closed. Connection ids are
  reused, so that user's next login could kick another player.
- A kept character whose player came back and left again while it was loading is despawned. Before,
  it stayed in the map with no owner.
- Characters on another map server are marked as online. They were marked under their user id,
  which nothing looks up.
- Taking an item from a storage slot that does not exist is refused with "invalid item index", not
  an internal server error.
- A player entering a map no longer loses their party or guild there when its cache runs out during
  the entry.

For custom server code:

- A map server no longer keeps every player's and guild's storage, so load a storage before you read
  it, as the kit's storage handlers do. One that is not loaded reads as empty, and writing it back
  would empty it.
- Reading a guild's storage with `GetStorageItemsAsync` reserves it. Writing it back with
  `UpdateStorageItemsAsync` and `DeleteStorageReservation` set releases it.
- A party or guild nobody in the map belongs to is not in `ServerPartyHandlers` or
  `ServerGuildHandlers` until a member enters.

## 1.5.2 (2026-11-28)

Rebuild your servers. Project settings and the HDRP content are unchanged.

- **Faster logins.** Since 1.5.1 a password was hashed with 210,000 rounds of PBKDF2 on the
  server loop, almost four seconds a login on a Unity server. The rounds are now a setting,
  `passwordHashIterations`, 1,000 unless you set it: a field on the Database Network Manager, a
  `serverConfig.json` key and the `-passwordHashIterations` argument.
- Each password hash stores its own rounds, so every account keeps working whatever the setting.
  Accounts hashed by 1.5.0 or 1.5.1 are re-hashed at their next login.
- A connection refused because its address already has too many open gets the "too many requests"
  error instead of a silent disconnect.

## 1.5.1 (2026-11-23)

Rebuild your servers and clients. On HDRP, reinstall the HDRP content: the `00Init` scene changed.

- **Security audit fixes**, for all nine high-severity findings:
  - A client could mark its own chat message as sent by the server to run GM commands, or post
    as another player.
  - Item and gold duplication is closed in vending, storage moves, the bank, mail and item drops.
  - Passwords are stored with PBKDF2 and a random salt per account instead of unsalted MD5.
    Existing accounts still log in and are upgraded when they do.
  - Builds validate TLS certificates. Only the editor still accepts any certificate, so a
    self-signed one no longer passes in a build.
- **Server secret.** One `serverSecret` per deployment protects the cluster and database ports.
  With a secret set, servers register with an HMAC and the database answers only connections that
  proved it. Without one, those ports answer connections from the same machine only, so servers
  on more than one machine must all be given the same secret (`-serverSecret`, an environment
  variable or `Config/serverConfig.json`).
- **Login flood protection.** The login server limits connections per address, requests per
  connection, login and registration attempts, and characters per account. Each limit is a field
  under Flood Protection on the Login Network Manager, a `serverConfig.json` key and an argument;
  `0` turns one off.
- **Server logs.** `BufferedServerLogHandlers` implements the server log hooks for combat,
  economy, social and session events, written to a file per group. It is set up in the demo's
  `00Init` scene.
- A custom `IDatabaseUserLogin` needs the new `NeedsRehash` method.
- Teleports and dashes on Simple and 2D movement reach every player.
- Raycast tracers play at full range on a miss.
- Zoom overrides are removed when a zoom is force-ended.
- A destroyed vehicle counts as no vehicle.
- Requirement lists show owned and required amounts.

## 1.5.0 (2026-11-23)

Tagged without a package. Everything it was meant to carry is in 1.5.1.

## 1.4.2 (2026-11-16)

- Asset Store validator fixes in the demo. Nothing looks different.
  - The sky shader is tagged for URP, and the crypt's sky uses it in place of Unity's built-in
    cubemap skybox.
  - The unused Built-in pipeline projector shader is removed.
  - The 64 collision meshes import no materials.
  - The three iron vein rock prefabs have zero root transforms.

## 1.4.1 (2026-11-16)

- **Root motion works in the demo**, for players and monsters. A player's Animator sits on the
  entity, where the kit's root motion hook expects it, and monsters get `NavMeshRootMotion`, which
  honours the per-animation root motion flag and keeps them on the nav mesh. Root rotation is
  still not applied.
- Corrections to the demo's credits.

## 1.4.0 (2026-11-16)

Rebuild your servers. If your own scripts or addons use the kit's UI or utility types from
outside the `MultiplayerARPG` namespace, add `using MultiplayerARPG;`.

- **Exploit fixes:**
  - Hit validation: a client could fake its distance to hit someone from across the map, or claim
    extra weapon spread to land up to 255 hits. The server checks both.
  - No more looting or interacting through walls.
  - A negative gold exploit in vending is closed, with more checks on each sale.
  - A player could accept their own trade or duel request and force it on someone else.
- Gear in every weapon set counts toward a character's total weight.
  `countSocketsWeightIntoTotal` on the GameInstance adds socketed items too (off by default).
- Every kit script's types live in a namespace. The UI and utility types that were global
  (`UIBase`, `UIList`, `GenericUtils` and about 40 more) are in `MultiplayerARPG`.
- Every demo model and skin has a prefab: 81 new ones, in each art pack's `Prefabs` folder.
- **Add-on Manager:** the addon list and the selected addon's details sit side by side. An install
  stays tied to the addon it started with, and a failed download no longer leaves Install and
  Delete disabled.
- The demo's title uses the code-drawn logo.

## 1.3.0 (2026-10-30)

- **`LiteNetLibManager.MigrateClient(address, port)`** reconnects a running client to another
  server while the game keeps going. The objects on the client's screen are adopted by the new
  server's spawns of the same objects instead of being destroyed and created again. Nothing
  changes for a game that doesn't call it.
- The PostgreSQL backend defaults to a database named `mmorpgtemplate`, the same as MySQL,
  instead of `mmorpg_kit`. With `pgDbName` unset, set it to `mmorpg_kit` or rename your database
  before you rebuild your servers.

## 1.2.1 (2026-10-29)

- The singleplayer scenes have proper lights and cameras on HDRP.
- The updater works in HDRP projects.
- A login server started without the central server can send players to maps again.
- Character saves that are not due yet no longer use up a tick's share of saves.

## 1.2.0 (2026-10-29)

Rebuild your servers and clients: the position format changed, so all of them must run the same
build. Players have to log in again, because older login tokens no longer validate.

- **Singleplayer demo.** Open `Demo/Scenes/00Init-Singleplayer` and press Play to play the island
  locally, with no map server to build. The MMO flow from `00Init` is unchanged.
- **Update in place.** Tools > Open MMORPG > Update > Check for Updates downloads only the files
  that changed since your release. It never overwrites a kit file you edited without asking, and
  it backs everything up first. Changes Since Install lists what you have edited, moved or
  deleted. The daily release check is off until you turn it on, and the updater never adds or
  removes packages.
- **Unit test suite**, over 1,100 tests, with fixes for the bugs it found:
  - Items lost or duplicated when stacks ran out, when refining or socketing, or when selling
    from a second weapon set.
  - A shop price overflow that let huge orders cost almost nothing.
  - Repair prices that ignored how worn the item was.
  - Guessable login tokens: they now use random bytes.
  - Saves that ignored the minimum save interval, or brought a deleted character back.
- **Position quantization** is on and has no world-edge limit, so any map size, negative
  coordinates and any height work. Distant entities send position updates in as few as 7 bytes,
  down from 12.
- The Render Pipeline Content window lists the packages a project no longer needs and never
  removes them itself.

## 1.1.4 (2026-10-26)

- Players are no longer locked out after a map server crashes. When a map server disconnects,
  the cluster server tells the others to drop its players from their online lists.
- `MapNetworkManager.BuildingPersistenceChannelId` can be overridden so that several processes
  serving one channel's map share the same buildings.

## 1.1.3 (2026-10-13)

- **Characters no longer lose progress between sessions.** A character save that arrived while
  another was waiting replaced it, so level, experience, gold and position could be left at an
  older value. Waiting saves now combine. Saves still queued when you stop Play in the editor are
  written instead of dropped.
- The Render Pipeline Content window has a Don't ask again button. Not now, or closing the
  window, keeps it shut until Unity restarts.

## 1.1.2 (2026-10-09)

- Shop signs and trim props are no longer dark at night. On URP they are lit by torches and
  lamps. On HDRP a sign's face gets a small glow of its own, tuned by Sign Glow on the sign
  material (0 turns it off).

## 1.1.1 (2026-10-09)

- The shop sign symbols in the HDRP version of the demo are dark paint on the boards again.
- Village NPCs turn to face whoever is talking to them, then return to where they were looking.

## 1.1.0 (2026-10-09)

- **HDRP.** The kit still imports as URP. In an HDRP project the Render Pipeline Content window
  opens by itself and installs the HDRP version of the demo's materials, shaders, scenes, lights
  and cameras, backing up anything you had edited. Tools > Open MMORPG > Install > Render Pipeline
  Content reopens it.

## 1.0.0 (2026-10-08)

- First release: the kit with the demo island.
