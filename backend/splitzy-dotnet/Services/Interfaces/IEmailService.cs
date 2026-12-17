namespace splitzy_dotnet.Services.Interfaces
{
    public interface IEmailService
    {
        Task SendAsync(string to, string subject, string html);

        /// <summary>
        /// Sends the same message to each recipient separately (nobody sees another address) over one SMTP
        /// connection, calling <paramref name="onSent"/> after each delivery. An address the server refuses for good, or
        /// that isn't a valid address, goes to <paramref name="onRejected"/> and the rest are still sent. Any other
        /// failure (connection, auth, server) throws: the recipients already passed to onSent got the message.
        /// </summary>
        Task SendToEachAsync(IReadOnlyCollection<string> recipients, string subject, string html, Func<string, Task> onSent, Func<string, Task> onRejected);
    }
}
