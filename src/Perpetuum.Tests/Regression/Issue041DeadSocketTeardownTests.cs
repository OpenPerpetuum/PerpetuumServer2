using System.Net;
using System.Net.Sockets;
using Perpetuum.Network;
using Perpetuum.Tests.Infrastructure;
using Xunit;

namespace Perpetuum.Tests.Regression
{
    /// <summary>
    /// ISSUE-041: a connection whose socket already reports itself disconnected must still raise
    /// <c>Disconnected</c>, or the session behind it is never torn down.
    /// </summary>
    [Collection(PerpetuumStaticsCollection.Name)]
    public class Issue041DeadSocketTeardownTests
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

        public Issue041DeadSocketTeardownTests(PerpetuumStaticsFixture fixture)
        {
            fixture.Logger.Clear();
        }

        [Fact]
        public void A_peer_reset_raises_disconnected()
        {
            (Socket server, Socket client) = ConnectedPair();
            using (client)
            {
                TcpConnection connection = new(server);
                using ManualResetEventSlim disconnected = new();
                connection.Disconnected += _ => disconnected.Set();
                connection.Receive();

                // A zero linger closes with RST instead of FIN, which is what a killed client does.
                client.LingerState = new LingerOption(true, 0);
                client.Close();

                Assert.True(disconnected.Wait(Timeout));
            }
        }

        [Fact]
        public void Receiving_on_a_dead_socket_raises_disconnected()
        {
            (Socket server, Socket client) = ConnectedPair();
            using (client)
            {
                TcpConnection connection = new(server);
                using ManualResetEventSlim disconnected = new();
                connection.Disconnected += _ => disconnected.Set();

                server.Disconnect(false);
                connection.Receive();

                Assert.True(disconnected.Wait(Timeout));
            }
        }

        private static (Socket Server, Socket Client) ConnectedPair()
        {
            using Socket listener = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            listener.Listen(1);

            Socket client = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            client.Connect(listener.LocalEndPoint!);

            return (listener.Accept(), client);
        }
    }
}
