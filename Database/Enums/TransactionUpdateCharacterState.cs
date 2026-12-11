namespace MultiplayerARPG.MMO
{
    [System.Flags]
    public enum TransactionUpdateCharacterState : uint
    {
        None = 0,
        Character = 1 << 0,
        Pk = 1 << 1,
        Mount = 1 << 2,
        Attributes = 1 << 3,
        Skills = 1 << 4,
        SkillUsages = 1 << 5,
        Buffs = 1 << 6,
        Items = 1 << 7,
        Summons = 1 << 8,
        Hotkeys = 1 << 9,
        Quests = 1 << 10,
        Currencies = 1 << 11,
        ServerCustomData = 1 << 12, // Server bools, ints, floats and so on
        PrivateCustomData = 1 << 13, // Private bools, ints, floats and so on
        PublicCustomData = 1 << 14, // Public bools, ints, floats and so on
        All = Character | Pk | Mount | Attributes | Skills | SkillUsages | Buffs | Items | Summons | Hotkeys | Quests | Currencies | ServerCustomData | PrivateCustomData | PublicCustomData,
    }

    public static class TransactionUpdateCharacterStateExtentions
    {
        public static bool Has(this TransactionUpdateCharacterState self, TransactionUpdateCharacterState flag)
        {
            return (self & flag) == flag;
        }

        /// <summary>
        /// A copy of what a save with this state writes: the character's own fields always, each list only when
        /// its flag is set. The lists left out are empty in the copy, so it is not the whole character:
        /// `MergeSavedParts` makes it one again. Keep the two in step
        /// </summary>
        public static PlayerCharacterData CloneSavedParts(this TransactionUpdateCharacterState self, IPlayerCharacterData from)
        {
            return from.CloneTo(new PlayerCharacterData(),
                withEquipWeapons: self.Has(TransactionUpdateCharacterState.Items),
                withAttributes: self.Has(TransactionUpdateCharacterState.Attributes),
                withSkills: self.Has(TransactionUpdateCharacterState.Skills),
                withSkillUsages: self.Has(TransactionUpdateCharacterState.SkillUsages),
                withBuffs: self.Has(TransactionUpdateCharacterState.Buffs),
                withEquipItems: self.Has(TransactionUpdateCharacterState.Items),
                withNonEquipItems: self.Has(TransactionUpdateCharacterState.Items),
                withSummons: self.Has(TransactionUpdateCharacterState.Summons),
                withHotkeys: self.Has(TransactionUpdateCharacterState.Hotkeys),
                withQuests: self.Has(TransactionUpdateCharacterState.Quests),
                withCurrencies: self.Has(TransactionUpdateCharacterState.Currencies),
                withServerCustomData: self.Has(TransactionUpdateCharacterState.ServerCustomData),
                withPrivateCustomData: self.Has(TransactionUpdateCharacterState.PrivateCustomData),
                withPublicCustomData: self.Has(TransactionUpdateCharacterState.PublicCustomData));
        }

        /// <summary>
        /// The whole character after a save with this state: its own fields and each list the state flags come from
        /// `saved`, each other list from `whole` (what was known before the save). A save may hold only the lists
        /// it flags (`CloneSavedParts`), so its other lists must never replace the known ones. Neither character
        /// is changed
        /// </summary>
        public static PlayerCharacterData MergeSavedParts(this TransactionUpdateCharacterState self, PlayerCharacterData saved, PlayerCharacterData whole)
        {
            if (whole == null || ReferenceEquals(saved, whole) || self.Has(TransactionUpdateCharacterState.All))
                return saved;
            PlayerCharacterData merged = saved.CloneTo(new PlayerCharacterData(),
                withEquipWeapons: false,
                withAttributes: false,
                withSkills: false,
                withSkillUsages: false,
                withBuffs: false,
                withEquipItems: false,
                withNonEquipItems: false,
                withSummons: false,
                withHotkeys: false,
                withQuests: false,
                withCurrencies: false,
                withServerCustomData: false,
                withPrivateCustomData: false,
                withPublicCustomData: false);
            PlayerCharacterData from = self.Has(TransactionUpdateCharacterState.Items) ? saved : whole;
            merged.SelectableWeaponSets = from.SelectableWeaponSets;
            merged.EquipItems = from.EquipItems;
            merged.NonEquipItems = from.NonEquipItems;
            merged.Attributes = (self.Has(TransactionUpdateCharacterState.Attributes) ? saved : whole).Attributes;
            merged.Skills = (self.Has(TransactionUpdateCharacterState.Skills) ? saved : whole).Skills;
            merged.SkillUsages = (self.Has(TransactionUpdateCharacterState.SkillUsages) ? saved : whole).SkillUsages;
            merged.Buffs = (self.Has(TransactionUpdateCharacterState.Buffs) ? saved : whole).Buffs;
            merged.Summons = (self.Has(TransactionUpdateCharacterState.Summons) ? saved : whole).Summons;
            merged.Hotkeys = (self.Has(TransactionUpdateCharacterState.Hotkeys) ? saved : whole).Hotkeys;
            merged.Quests = (self.Has(TransactionUpdateCharacterState.Quests) ? saved : whole).Quests;
#if !DISABLE_CUSTOM_CHARACTER_CURRENCIES
            merged.Currencies = (self.Has(TransactionUpdateCharacterState.Currencies) ? saved : whole).Currencies;
#endif
#if !DISABLE_CUSTOM_CHARACTER_DATA
            from = self.Has(TransactionUpdateCharacterState.ServerCustomData) ? saved : whole;
            merged.ServerBools = from.ServerBools;
            merged.ServerInts = from.ServerInts;
            merged.ServerFloats = from.ServerFloats;
            from = self.Has(TransactionUpdateCharacterState.PrivateCustomData) ? saved : whole;
            merged.PrivateBools = from.PrivateBools;
            merged.PrivateInts = from.PrivateInts;
            merged.PrivateFloats = from.PrivateFloats;
            from = self.Has(TransactionUpdateCharacterState.PublicCustomData) ? saved : whole;
            merged.PublicBools = from.PublicBools;
            merged.PublicInts = from.PublicInts;
            merged.PublicFloats = from.PublicFloats;
#endif
            return merged;
        }
    }
}
