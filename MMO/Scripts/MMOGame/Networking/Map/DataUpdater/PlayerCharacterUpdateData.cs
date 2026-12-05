using Cysharp.Threading.Tasks;

namespace MultiplayerARPG.MMO
{
    public class PlayerCharacterUpdateData
    {
#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        public TransactionUpdateCharacterState _updateState;
        public PlayerCharacterData _playerCharacterData;
        // Counts Update calls, so a save can tell whether newer data arrived while it ran
        private int _version;

        public void Update(TransactionUpdateCharacterState appendState, IPlayerCharacterData playerCharacterData)
        {
            _playerCharacterData = null;
            if (playerCharacterData == null)
                return;
            _version++;
            _updateState |= appendState;
            // The DB only writes the parts flagged in _updateState, so clone only those (position-only saves skip inventory etc.)
            _playerCharacterData = playerCharacterData.CloneTo(new PlayerCharacterData(),
                withEquipWeapons: _updateState.Has(TransactionUpdateCharacterState.Items),
                withAttributes: _updateState.Has(TransactionUpdateCharacterState.Attributes),
                withSkills: _updateState.Has(TransactionUpdateCharacterState.Skills),
                withSkillUsages: _updateState.Has(TransactionUpdateCharacterState.SkillUsages),
                withBuffs: _updateState.Has(TransactionUpdateCharacterState.Buffs),
                withEquipItems: _updateState.Has(TransactionUpdateCharacterState.Items),
                withNonEquipItems: _updateState.Has(TransactionUpdateCharacterState.Items),
                withSummons: _updateState.Has(TransactionUpdateCharacterState.Summons),
                withHotkeys: _updateState.Has(TransactionUpdateCharacterState.Hotkeys),
                withQuests: _updateState.Has(TransactionUpdateCharacterState.Quests),
                withCurrencies: _updateState.Has(TransactionUpdateCharacterState.Currencies),
                withServerCustomData: _updateState.Has(TransactionUpdateCharacterState.ServerCustomData),
                withPrivateCustomData: _updateState.Has(TransactionUpdateCharacterState.PrivateCustomData),
                withPublicCustomData: _updateState.Has(TransactionUpdateCharacterState.PublicCustomData));
        }

        public async UniTask<bool> ProceedSave(MapNetworkManagerDataUpdater updater)
        {
            if (_playerCharacterData == null || _updateState == TransactionUpdateCharacterState.None)
            {
                updater.PlayerCharacterDataSaved(_playerCharacterData.Id);
                return true;
            }
            int version = _version;
            if (await updater.Manager.SaveCharacter(_updateState, _playerCharacterData))
            {
                // Data updated during the save is newer than what was saved: keep it for the next proceed
                if (version != _version)
                    return true;
                updater.PlayerCharacterDataSaved(_playerCharacterData.Id);
                _updateState = TransactionUpdateCharacterState.None;
                _playerCharacterData = null;
                return true;
            }
            return false;
        }
#endif
    }
}