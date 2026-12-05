using Cysharp.Threading.Tasks;

namespace MultiplayerARPG.MMO
{
    public class BuildingUpdateData
    {
#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
        private TransactionUpdateBuildingState _updateState;
        public TransactionUpdateBuildingState UpdateState => _updateState;
        private BuildingSaveData _buildingSaveData;
        public BuildingSaveData BuildingSaveData => _buildingSaveData;
        // Counts Update calls, so a save can tell whether newer data arrived while it ran
        private int _version;

        public void Update(TransactionUpdateBuildingState appendState, IBuildingSaveData buildingSaveData)
        {
            _buildingSaveData = null;
            if (buildingSaveData == null)
                return;
            _version++;
            _updateState |= appendState;
            _buildingSaveData = buildingSaveData.CloneTo(new BuildingSaveData());
        }

        public async UniTask<bool> ProceedSave(MapNetworkManagerDataUpdater updater)
        {
            if (_buildingSaveData == null || _updateState == TransactionUpdateBuildingState.None)
            {
                updater.BuildingDataSaved(_buildingSaveData.Id);
                return true;
            }
            int version = _version;
            if (await updater.Manager.SaveBuilding(_updateState, _buildingSaveData))
            {
                // Data updated during the save is newer than what was saved: keep it for the next proceed
                if (version != _version)
                    return true;
                updater.BuildingDataSaved(_buildingSaveData.Id);
                _updateState = TransactionUpdateBuildingState.None;
                _buildingSaveData = null;
                return true;
            }
            return false;
        }
#endif
    }
}