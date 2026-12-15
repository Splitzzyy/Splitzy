using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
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
    }
}
