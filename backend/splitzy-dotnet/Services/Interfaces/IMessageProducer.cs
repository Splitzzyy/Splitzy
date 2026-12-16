namespace splitzy_dotnet.Services.Interfaces
{
    public interface IMessageProducer
    {
        /// <summary>Publishes to the email queue (MessagingService:MainQueue).</summary>
        Task SendMessageAsync<T>(T message);

        /// <summary>Publishes to the named queue, declaring it if it does not exist.</summary>
        Task SendMessageAsync<T>(T message, string queue);
    }
}
