#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
using System.Collections;
using System.Collections.Generic;
using MultiplayerARPG;
using MultiplayerARPG.MMO;
using NUnit.Framework;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// The first user bug report (v1.1.2): after a quest turn-in and logout, level, exp and
    /// position rolled back while the quest saved. A newer partial save (Quests only) replaced the
    /// waiting full save, so the characters row was never written. Fixed in v1.1.3.
    /// </summary>
    [Category(TestCategories.Logic)]
    public class DatabaseCharacterSaveSchedulerTests : KitTestFixture
    {
        private DatabaseCharacterSaveScheduler _scheduler;
        private PlayerCharacterData _character;

        [SetUp]
        public void SetUp()
        {
            // Never started, so nothing is saved and what waits can be read back.
            _scheduler = new DatabaseCharacterSaveScheduler(null, 1, 100, 1, 20f, 5f);
            _character = TestCharacters.NewPlayer();
        }

        private UpdateCharacterReq Save(TransactionUpdateCharacterState state, List<CharacterBuff> summonBuffs = null, bool deleteStorageReservation = false)
        {
            return new UpdateCharacterReq()
            {
                State = state,
                CharacterData = _character,
                SummonBuffs = summonBuffs,
                DeleteStorageReservation = deleteStorageReservation,
            };
        }

        private UpdateCharacterReq Waiting()
        {
            IDictionary pending = TestReflection.GetField<IDictionary>(_scheduler, "_pending");
            Assert.That(pending.Contains(_character.Id), "a save is waiting");
            return TestReflection.GetField<UpdateCharacterReq>(pending[_character.Id], "Request");
        }

        [Test]
        public void ANewerPartialSaveKeepsTheWaitingSavesTables()
        {
            _scheduler.Enqueue(Save(TransactionUpdateCharacterState.All));
            _scheduler.Enqueue(Save(TransactionUpdateCharacterState.Quests));

            Assert.That(Waiting().State, Is.EqualTo(TransactionUpdateCharacterState.All));
        }

        [Test]
        public void SummonsFromTheOlderSaveSurviveANewerSaveWithoutThem()
        {
            List<CharacterBuff> summonBuffs = new List<CharacterBuff>();
            _scheduler.Enqueue(Save(TransactionUpdateCharacterState.Summons, summonBuffs));
            _scheduler.Enqueue(Save(TransactionUpdateCharacterState.Character));

            UpdateCharacterReq waiting = Waiting();
            Assert.That(waiting.State, Is.EqualTo(TransactionUpdateCharacterState.Summons | TransactionUpdateCharacterState.Character));
            Assert.That(waiting.SummonBuffs, Is.SameAs(summonBuffs));
        }

        [Test]
        public void AStorageReservationDeleteIsNotForgotten()
        {
            _scheduler.Enqueue(Save(TransactionUpdateCharacterState.Character, deleteStorageReservation: true));
            _scheduler.Enqueue(Save(TransactionUpdateCharacterState.Items));

            Assert.That(Waiting().DeleteStorageReservation, Is.True);
        }

        /// <summary>
        /// v1.7.0 to v1.7.2: a map server sends only the lists a save flags. A waiting save of the
        /// items joined by a save of the position took the newer save's character whole, empty item
        /// lists included, with both flags: the inventory was written empty.
        /// </summary>
        [Test]
        public void AWaitingSavesListsAreKeptWhenANewerSaveDoesNotHoldThem()
        {
            _character = CharacterDataSerializationTests.Veteran();
            _scheduler.Enqueue(new UpdateCharacterReq()
            {
                State = TransactionUpdateCharacterState.Items,
                CharacterData = TransactionUpdateCharacterState.Items.CloneSavedParts(_character),
            });
            _character.Level = 43;
            PlayerCharacterData positionOnly = TransactionUpdateCharacterState.Character.CloneSavedParts(_character);
            Assert.That(positionOnly.NonEquipItems, Is.Empty, "the newer save holds no items");
            _scheduler.Enqueue(new UpdateCharacterReq()
            {
                State = TransactionUpdateCharacterState.Character,
                CharacterData = positionOnly,
            });

            UpdateCharacterReq waiting = Waiting();
            Assert.That(waiting.State, Is.EqualTo(TransactionUpdateCharacterState.Items | TransactionUpdateCharacterState.Character));
            Assert.That(waiting.CharacterData.Level, Is.EqualTo(43), "the newer save's own fields");
            Assert.That(waiting.CharacterData.NonEquipItems.Count, Is.EqualTo(_character.NonEquipItems.Count), "the older save's bag");
            Assert.That(waiting.CharacterData.EquipItems.Count, Is.EqualTo(_character.EquipItems.Count), "its worn items");
            Assert.That(waiting.CharacterData.SelectableWeaponSets.Count, Is.EqualTo(_character.SelectableWeaponSets.Count), "and its weapon sets");
        }

        private static IEnumerable<TransactionUpdateCharacterState> EveryTable()
        {
            foreach (TransactionUpdateCharacterState flag in System.Enum.GetValues(typeof(TransactionUpdateCharacterState)))
                yield return flag;
            yield return TransactionUpdateCharacterState.Items | TransactionUpdateCharacterState.Quests;
        }

        /// <summary>
        /// CloneSavedParts leaves lists out and MergeSavedParts puts them back: a list one of them
        /// knows and the other does not is lost from the character.
        /// </summary>
        [TestCaseSource(nameof(EveryTable))]
        public void ASaveOfAnyTablesMergedWithTheKnownCharacterIsTheWholeCharacter(TransactionUpdateCharacterState state)
        {
            // A copy of a copy is the same character; a first copy is not quite (empty weapon slots get an id).
            PlayerCharacterData veteran = TransactionUpdateCharacterState.All.CloneSavedParts(CharacterDataSerializationTests.Veteran());
            PlayerCharacterData saved = state.CloneSavedParts(veteran);

            PlayerCharacterData merged = state.MergeSavedParts(saved, TransactionUpdateCharacterState.All.CloneSavedParts(veteran));
            Assert.That(TestNetData.Differences(veteran, merged), Is.Empty, "nothing is lost");

            // Against a character with no lists, what is left is what the save itself held.
            PlayerCharacterData fromSaveAlone = state.MergeSavedParts(saved, TestCharacters.NewPlayer());
            Assert.That(TestNetData.Differences(saved, fromSaveAlone), Is.Empty, "the lists it flags are its own");
        }
    }
}
#endif
