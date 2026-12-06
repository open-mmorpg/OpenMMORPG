using LiteNetLib.Utils;
using System.Collections.Generic;

namespace MultiplayerARPG
{
    [System.Serializable]
    public partial struct UpdateSocialMemberMessage : INetSerializable
    {
        public enum UpdateType : byte
        {
            Add,
            Update,
            Remove,
            Clear,
            // Several members' updates in one packet
            UpdateMany,
        }
        public UpdateType type;
        public int socialId;
        public SocialCharacterData character;
        // For UpdateMany only
        public List<SocialCharacterData> characters;

        public void Deserialize(NetDataReader reader)
        {
            type = (UpdateType)reader.GetByte();
            socialId = reader.GetPackedInt();
            // Get social member data
            switch (type)
            {
                case UpdateType.Add:
                case UpdateType.Update:
                    character = reader.Get<SocialCharacterData>();
                    break;
                case UpdateType.Remove:
                    character.id = reader.GetString();
                    break;
                case UpdateType.UpdateMany:
                    int count = reader.GetPackedInt();
                    // The count comes from the packet: bound it before allocating
                    if (count < 0 || count > ushort.MaxValue)
                        throw new System.InvalidOperationException($"Invalid social member count: {count}");
                    characters = new List<SocialCharacterData>(count);
                    for (int i = 0; i < count; ++i)
                        characters.Add(reader.Get<SocialCharacterData>());
                    break;
            }
        }

        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)type);
            writer.PutPackedInt(socialId);
            // Put social member data
            switch (type)
            {
                case UpdateType.Add:
                case UpdateType.Update:
                    writer.Put(character);
                    break;
                case UpdateType.Remove:
                    writer.Put(character.id);
                    break;
                case UpdateType.UpdateMany:
                    int count = characters == null ? 0 : characters.Count;
                    writer.PutPackedInt(count);
                    for (int i = 0; i < count; ++i)
                        writer.Put(characters[i]);
                    break;
            }
        }
    }
}
