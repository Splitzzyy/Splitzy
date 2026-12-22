using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Services.Interfaces;

namespace splitzy_dotnet.Services
{
    public class EMailService : IEmailService
    {
        private readonly ILogger<EMailService> _logger;
        private readonly ISplitzyConfig _config;
        public EMailService(ILogger<EMailService> logger, ISplitzyConfig config)
        {
            _logger = logger;
            _config = config;
        }

        public async Task SendAsync(string to, string subject, string html)
        {
            using var message = NewMessage(to, subject, html);
            using var smtp = NewClient();

            try
            {
                await ConnectAsync(smtp);

                await smtp.SendAsync(message);
            }
            catch (Exception ex)
            {
                // Type only: an SMTP error text can contain the recipient's address
                _logger.LogError("Error sending email: {Error}", ex.GetType().Name);
                throw;
            }
            finally
            {
                await smtp.DisconnectAsync(true);
            }
        }

        public async Task SendToEachAsync(IReadOnlyCollection<string> recipients, string subject, string html, Func<string, Task> onSent, Func<string, Task> onRejected)
        {
            if (recipients.Count == 0)
                return;

            using var smtp = NewClient();
            try
            {
                await ConnectAsync(smtp);
                foreach (var to in recipients)
                {
                    try
                    {
                        using var message = NewMessage(to, subject, html);
                        await smtp.SendAsync(message);
                    }
                    catch (Exception ex) when (IsRecipientRejection(ex))
                    {
                        // MailKit resets the transaction after a refused RCPT; the connection stays usable
                        _logger.LogWarning("Email recipient refused: {Error}", ex.GetType().Name);
                        await onRejected(to);
                        continue;
                    }
                    await onSent(to);
                }
            }
            catch (Exception ex)
            {
                // Type only: an SMTP error text can contain the recipient's address
                _logger.LogError("Error sending email to {Count} recipients: {Error}", recipients.Count, ex.GetType().Name);
                throw;
            }
            finally
            {
                await smtp.DisconnectAsync(true);
            }
        }

        private MimeMessage NewMessage(string to, string subject, string html)
        {
            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(_config.Email.Name, _config.Email.Address));
            message.To.Add(MailboxAddress.Parse(to));
            message.Subject = subject;
            message.Body = new BodyBuilder { HtmlBody = html }.ToMessageBody();
            return message;
        }

        private SmtpClient NewClient()
        {
            var smtp = new SmtpClient();
            smtp.ServerCertificateValidationCallback = (_, _, chain, errors) =>
            {
                if (errors == SslPolicyErrors.None)
                    return true;
                if (!IsOnlyRevocationUnknown(errors, chain?.ChainStatus.Select(s => s.Status) ?? []))
                    return false;
                _logger.LogWarning("SMTP certificate revocation could not be checked (CRL unreachable); accepting the otherwise valid certificate");
                return true;
            };
            return smtp;
        }

        private async Task ConnectAsync(SmtpClient smtp)
        {
            await smtp.ConnectAsync(_config.Email.Host, _config.Email.Port, SecureSocketOptions.StartTls);
            await smtp.AuthenticateAsync(_config.Email.Address, _config.Email.Token);
        }

        private const X509ChainStatusFlags RevocationUnknown =
            X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation;

        /// <summary>
        /// A problem with one address only, that retrying won't fix: the server refused the recipient for good (5xx on
        /// RCPT) or the address can't be parsed. Everything else (connection, auth, sender, message, 4xx) is not.
        /// </summary>
        public static bool IsRecipientRejection(Exception ex) => ex switch
        {
            ParseException => true,
            SmtpCommandException { ErrorCode: SmtpErrorCode.RecipientNotAccepted } c => (int)c.StatusCode >= 500,
            _ => false
        };

        /// <summary>
        /// Soft-fail revocation, like browsers: the SMTP certificate is accepted when its only problem is that its
        /// revocation status couldn't be fetched (Gmail's certificates list only a CRL over plain HTTP, no OCSP).
        /// A revoked, expired, untrusted or wrong-host certificate is still rejected.
        /// </summary>
        public static bool IsOnlyRevocationUnknown(SslPolicyErrors errors, IEnumerable<X509ChainStatusFlags> chainStatus) =>
            errors == SslPolicyErrors.RemoteCertificateChainErrors
            && chainStatus.Any()
            && chainStatus.All(s => s != X509ChainStatusFlags.NoError && (s & ~RevocationUnknown) == 0);
    }
}