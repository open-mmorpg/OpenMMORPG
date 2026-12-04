using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace MultiplayerARPG
{
    [AutoStaticsCleanup]
    public static partial class UIChatHistory
    {
        public const int MAX_CHAT_HISTORY = 50;
        public static readonly List<ChatMessage> ChatMessages = new List<ChatMessage>();

        /// <summary>
        /// Every Play, not once in a static constructor: without a domain reload a static constructor does not run
        /// again, and the client's chat event loses its handlers when a Play starts.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Subscribe()
        {
            ClientGenericActions.onClientReceiveChatMessage -= OnReceiveChat;
            ClientGenericActions.onClientReceiveChatMessage += OnReceiveChat;
        }

        private static void OnReceiveChat(ChatMessage chatMessage)
        {
            ChatMessages.Add(chatMessage);
            if (ChatMessages.Count > MAX_CHAT_HISTORY)
                ChatMessages.RemoveAt(0);
        }
    }
}
