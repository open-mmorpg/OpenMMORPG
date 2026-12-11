using Cysharp.Threading.Tasks;

namespace MultiplayerARPG.MMO
{
    public class PlayerCharacterUpdateData
    {
#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        public TransactionUpdateCharacterState _updateState;
        // The copy that is saved: taken once per save, in ProceedSave, not on every change
        public PlayerCharacterData _playerCharacterData;
        // The live character, while it has changes newer than the copy
        private IPlayerCharacterData _source;
        private string _id;
        // Counts Update calls, so a save can tell whether newer data arrived while it ran
        private int _version;

        public void Update(TransactionUpdateCharacterState appendState, IPlayerCharacterData playerCharacterData)
        {
            if (playerCharacterData == null)
                return;
            _version++;
            _updateState |= appendState;
            _source = playerCharacterData;
            _id = playerCharacterData.Id;
        }

        /// <summary>
        /// Copies the live character's pending changes. Called by ProceedSave, and when the character is destroyed
        /// before that.
        /// </summary>
        public void TakeSnapshot()
        {
            if (_source == null)
                return;
            // The DB only writes the parts flagged in _updateState, so clone only those (position-only saves skip inventory etc.).
            // The database server puts the other lists back from the character it has (MergeSavedParts)
            _playerCharacterData = _updateState.CloneSavedParts(_source);
            _source = null;
        }

        public async UniTask<bool> ProceedSave(MapNetworkManagerDataUpdater updater)
        {
            TakeSnapshot();
            if (_playerCharacterData == null || _updateState == TransactionUpdateCharacterState.None)
            {
                updater.PlayerCharacterDataSaved(_id);
                return true;
            }
            int version = _version;
            if (await updater.Manager.SaveCharacter(_updateState, _playerCharacterData))
            {
                // Data updated during the save is newer than what was saved: keep it for the next proceed
                if (version != _version)
                    return true;
                updater.PlayerCharacterDataSaved(_id);
                _updateState = TransactionUpdateCharacterState.None;
                _playerCharacterData = null;
                return true;
            }
            return false;
        }
#endif
    }
}