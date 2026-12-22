namespace splitzy_dotnet.Models
{
    public class EmailMessage
    {
        public string ToEmail { get; set; }
        public string TemplateType { get; set; }
        public object Payload { get; set; }
        public int RetryCount { get; set; } = 0;
    }
}

