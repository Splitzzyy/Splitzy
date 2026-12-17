using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using MailKit.Net.Smtp;
using MimeKit;
using splitzy_dotnet.Services;
using static System.Security.Cryptography.X509Certificates.X509ChainStatusFlags;

namespace spllitzy_dotnet_tests
{
    /// <summary>
    /// SMTP TLS soft-fails revocation only: production failed every email with "unable to get certificate CRL" when the
    /// pod couldn't fetch Gmail's CRL (its certificates have no OCSP URL). Any other certificate problem still fails.
    /// </summary>
    [TestFixture]
    public class EmailCertificatePolicyTests
    {
        private const SslPolicyErrors Chain = SslPolicyErrors.RemoteCertificateChainErrors;

        [Test]
        public void CrlUnreachable_IsAccepted() =>
            Assert.That(EMailService.IsOnlyRevocationUnknown(Chain, [RevocationStatusUnknown, OfflineRevocation, RevocationStatusUnknown, OfflineRevocation]), Is.True);

        [TestCase(Revoked)]
        [TestCase(UntrustedRoot)]
        [TestCase(NotTimeValid)]
        [TestCase(PartialChain)]
        [TestCase(NotSignatureValid)]
        public void OtherChainProblem_IsRejected_EvenWithRevocationUnknown(X509ChainStatusFlags problem)
        {
            Assert.That(EMailService.IsOnlyRevocationUnknown(Chain, [RevocationStatusUnknown, problem]), Is.False);
            Assert.That(EMailService.IsOnlyRevocationUnknown(Chain, [RevocationStatusUnknown | problem]), Is.False);
        }

        [TestCase(SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors)]
        [TestCase(SslPolicyErrors.RemoteCertificateNotAvailable)]
        [TestCase(SslPolicyErrors.RemoteCertificateNameMismatch)]
        public void WrongHostOrNoCertificate_IsRejected(SslPolicyErrors errors) =>
            Assert.That(EMailService.IsOnlyRevocationUnknown(errors, [RevocationStatusUnknown]), Is.False);

        [Test]
        public void ChainErrorWithoutStatus_IsRejected()
        {
            Assert.That(EMailService.IsOnlyRevocationUnknown(Chain, []), Is.False);
            Assert.That(EMailService.IsOnlyRevocationUnknown(Chain, [NoError]), Is.False);
        }
    
        // OPS-4: a refused or malformed address must not stop the batch send to everyone after it
        [Test]
        public void RecipientProblems_AreSkippedPerMessage()
        {
            Assert.That(EMailService.IsRecipientRejection(new SmtpCommandException(SmtpErrorCode.RecipientNotAccepted, SmtpStatusCode.MailboxUnavailable, "550")), Is.True);
            Assert.That(EMailService.IsRecipientRejection(new ParseException("bad address", 0, 0)), Is.True);
        }

        [Test]
        public void ConnectionAuthOrServerProblems_AbortTheBatch()
        {
            Assert.That(EMailService.IsRecipientRejection(new SmtpCommandException(SmtpErrorCode.SenderNotAccepted, SmtpStatusCode.MailboxUnavailable, "550")), Is.False);
            Assert.That(EMailService.IsRecipientRejection(new SmtpCommandException(SmtpErrorCode.MessageNotAccepted, SmtpStatusCode.TransactionFailed, "554")), Is.False);
            Assert.That(EMailService.IsRecipientRejection(new SmtpCommandException(SmtpErrorCode.RecipientNotAccepted, SmtpStatusCode.MailboxBusy, "450")), Is.False, "temporary: retry next run");
            Assert.That(EMailService.IsRecipientRejection(new SmtpProtocolException("lost")), Is.False);
            Assert.That(EMailService.IsRecipientRejection(new IOException("reset")), Is.False);
            Assert.That(EMailService.IsRecipientRejection(new MailKit.Security.AuthenticationException()), Is.False);
        }
}
}
