// The map servers reach the database through MMOServerInstance, which the kit compiles for server
// builds only; match its condition.
#if (UNITY_EDITOR || UNITY_SERVER || !EXCLUDE_SERVER_CODES) && UNITY_STANDALONE
using System;
using System.Collections.Generic;
using System.Reflection;
using Cysharp.Threading.Tasks;
using LiteNetLib.Utils;
using LiteNetLibManager;
using MultiplayerARPG.MMO;
using Unity.Scripting.LifecycleManagement;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// A database client whose answers wait until <see cref="DeliverAll"/>, over a real
    /// <see cref="TestDatabaseServer"/>. <see cref="TestDatabaseClient"/> answers at once, so two
    /// requests never overlap with it. With this one a test sends several, and each handler stops
    /// at its first database call, as it does while a real server waits for the network. Requests
    /// then reach the database in the order they were sent, one step of each handler at a time.
    /// </summary>
    [NoAutoStaticsCleanup]
    public class TestDelayedDatabaseClient : DispatchProxy
    {
        private static readonly MethodInfo s_send = typeof(TestDelayedDatabaseClient).GetMethod(nameof(Send), BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo s_sendWithoutData = typeof(TestDelayedDatabaseClient).GetMethod(nameof(SendWithoutData), BindingFlags.Instance | BindingFlags.NonPublic);

        private readonly Queue<Action> _waiting = new Queue<Action>();
        private TestDatabaseServer _server;

        /// <summary>Client methods (use nameof) which answer with an error, without reaching the database.</summary>
        public HashSet<string> Fail { get; } = new HashSet<string>();

        /// <summary>Client methods (use nameof) which throw.</summary>
        public HashSet<string> Throw { get; } = new HashSet<string>();

        /// <summary>The names of the client methods called, in order.</summary>
        public List<string> Calls { get; } = new List<string>();

        /// <summary>Makes a client of <paramref name="server"/> the one of MMOServerInstance.Singleton until the test ends.</summary>
        public static TestDelayedDatabaseClient Install(TestObjects objects, TestDatabaseServer server)
        {
            // Sets the instance up, and puts the previous one back after the test
            TestDatabaseClient.Install(objects);
            IDatabaseClient client = Create<IDatabaseClient, TestDelayedDatabaseClient>();
            TestReflection.SetField(MMOServerInstance.Singleton, "_customDatabaseClient", client);
            TestDelayedDatabaseClient delayed = (TestDelayedDatabaseClient)(object)client;
            delayed._server = server;
            return delayed;
        }

        /// <summary>Answers the oldest waiting request. False when nothing waits.</summary>
        public bool DeliverNext()
        {
            if (_waiting.Count == 0)
                return false;
            _waiting.Dequeue()();
            return true;
        }

        /// <summary>Answers every waiting request, and those the answers lead to.</summary>
        public void DeliverAll()
        {
            while (DeliverNext()) { }
        }

        protected override object Invoke(MethodInfo method, object[] args)
        {
            Calls.Add(method.Name);
            if (Throw.Contains(method.Name))
                throw new InvalidOperationException(method.Name + " broke");
            // UniTask<DatabaseApiResult<TResponse>>, or UniTask<DatabaseApiResult> for a call which returns no data
            Type result = method.ReturnType.GetGenericArguments()[0];
            MethodInfo send = result.IsGenericType
                ? s_send.MakeGenericMethod(args[0].GetType(), result.GetGenericArguments()[0])
                : s_sendWithoutData.MakeGenericMethod(args[0].GetType());
            return send.Invoke(this, new[] { method.Name, args[0] });
        }

        private UniTask<DatabaseApiResult<TResponse>> Send<TRequest, TResponse>(string method, TRequest request)
            where TRequest : struct, INetSerializable
            where TResponse : INetSerializable
        {
            UniTaskCompletionSource<DatabaseApiResult<TResponse>> source = new UniTaskCompletionSource<DatabaseApiResult<TResponse>>();
            _waiting.Enqueue(() =>
            {
                if (Fail.Contains(method))
                {
                    source.TrySetResult(new DatabaseApiResult<TResponse>() { IsError = true });
                    return;
                }
                string handler = method.Substring(0, method.Length - "Async".Length);
                TestDatabaseServer.Reply<TResponse> reply = _server.Request<TRequest, TResponse>(handler, request);
                source.TrySetResult(new DatabaseApiResult<TResponse>() { IsError = reply.Code != AckResponseCode.Success, Response = reply.Response });
            });
            return source.Task;
        }

        private async UniTask<DatabaseApiResult> SendWithoutData<TRequest>(string method, TRequest request)
            where TRequest : struct, INetSerializable
        {
            DatabaseApiResult<EmptyMessage> result = await Send<TRequest, EmptyMessage>(method, request);
            return new DatabaseApiResult() { IsError = result.IsError };
        }
    }
}
#endif
