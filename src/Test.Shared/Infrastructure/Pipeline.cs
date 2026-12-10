namespace Test.Shared.Infrastructure
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading.Tasks;

    /// <summary>
    /// Sends many commands in one write and reads exactly their replies.
    /// </summary>
    public static class Pipeline
    {

        #region Public-Methods

        /// <summary>
        /// Sends the commands in one write and waits for one reply per command.
        /// </summary>
        /// <param name="client">The connected client.</param>
        /// <param name="commands">The commands, each the name followed by its arguments.</param>
        /// <returns>The parsed replies, in order.</returns>
        /// <exception cref="TimeoutException">Thrown when the replies do not all arrive within 30 seconds.</exception>
        public static async Task<List<object>> SendAsync(RespRawClient client, IReadOnlyList<string[]> commands)
        {
            StringBuilder payload = new StringBuilder();
            foreach (string[] command in commands) payload.Append(ServerFixture.BuildCommand(command));
            await client.SendAsync(payload.ToString()).ConfigureAwait(false);

            StringBuilder received = new StringBuilder();
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (!RespReply.HasReplies(received.ToString(), commands.Count))
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("Received " + received.Length + " bytes, not every reply.");
                received.Append(await client.ReadAvailableAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false));
            }

            return RespReply.ParseAll(received.ToString());
        }

        /// <summary>
        /// Sends one command and parses its reply.
        /// </summary>
        /// <param name="client">The connected client.</param>
        /// <param name="args">The command name followed by its arguments.</param>
        /// <returns>The parsed reply.</returns>
        public static async Task<object> SendOneAsync(RespRawClient client, params string[] args)
        {
            List<object> replies = await SendAsync(client, new List<string[]> { args }).ConfigureAwait(false);
            return replies[0];
        }

        #endregion

    }
}
