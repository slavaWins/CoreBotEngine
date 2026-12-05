using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace CoreBotEngine.Payments.Tinkoff
{
    /// <summary>
    /// securepay.tinkoff.ru работает на сертификате Минцифры (Russian Trusted CA), которого нет в стандартных
    /// хранилищах Windows/Linux. Доверяем ему только для запросов к банку: в систему ничего не ставится.
    /// Сертификаты (PEM или DER, *.crt/*.cer/*.pem) лежат в CertsDir.
    /// </summary>
    public sealed class TinkoffCertificates
    {
        private readonly X509Certificate2Collection _roots = new();
        private readonly X509Certificate2Collection _intermediates = new();

        public int Count => _roots.Count + _intermediates.Count;

        public string Directory { get; }

        public TinkoffCertificates(TinkoffSettings settings)
        {
            Directory = string.IsNullOrWhiteSpace(settings.CertsDir)
                ? Path.Combine(AppContext.BaseDirectory, "Certs", "Tinkoff")
                : settings.CertsDir;

            Load();
        }

        private void Load()
        {
            if (!System.IO.Directory.Exists(Directory))
            {
                Log.Warning("[Tinkoff] certs dir not found: {Dir}. Без сертификатов Минцифры API банка может быть недоступно", Directory);
                return;
            }

            var files = System.IO.Directory.GetFiles(Directory)
                .Where(f => f.EndsWith(".crt", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".cer", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".pem", StringComparison.OrdinalIgnoreCase))
                .Where(f => !Path.GetFileName(f).StartsWith('_'));

            foreach (var file in files)
            {
                try
                {
                    var bytes = File.ReadAllBytes(file);
                    var text = System.Text.Encoding.ASCII.GetString(bytes);

                    var certs = new X509Certificate2Collection();
                    if (text.Contains("-----BEGIN CERTIFICATE-----")) certs.ImportFromPem(text);
                    else certs.Add(X509CertificateLoader.LoadCertificate(bytes));

                    foreach (var cert in certs)
                    {
                        // самоподписанный — корневой
                        if (cert.SubjectName.RawData.AsSpan().SequenceEqual(cert.IssuerName.RawData)) _roots.Add(cert);
                        else _intermediates.Add(cert);
                    }
                }
                catch (Exception ex)
                {
                    // ГОСТ-сертификаты .NET может не прочитать — они и не нужны для RSA-цепочки банка
                    Log.Warning("[Tinkoff] can't load cert {File}: {Err}", Path.GetFileName(file), ex.Message);
                }
            }

            Log.Information("[Tinkoff] certs loaded: {Roots} root, {Sub} intermediate", _roots.Count, _intermediates.Count);
        }

        /// <summary> Проверка сертификата сервера: системная цепочка, а если она не сошлась — цепочка до корней Минцифры </summary>
        public bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
        {
            if (errors == SslPolicyErrors.None) return true;
            if (certificate == null) return false;

            // Неверное имя хоста или нет сертификата — не лечим
            if ((errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != 0)
            {
                Log.Warning("[Tinkoff] TLS error: {Errors}", errors);
                return false;
            }

            if (_roots.Count == 0)
            {
                Log.Warning("[Tinkoff] TLS chain error and no Russian Trusted CA loaded (dir: {Dir})", Directory);
                return false;
            }

            using var cert = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
            using var custom = new X509Chain();

            custom.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            custom.ChainPolicy.CustomTrustStore.AddRange(_roots);
            custom.ChainPolicy.ExtraStore.AddRange(_intermediates);

            // промежуточные, которые прислал сам сервер
            if (chain != null)
            {
                foreach (var element in chain.ChainElements) custom.ChainPolicy.ExtraStore.Add(element.Certificate);
            }

            // CRL Минцифры из контейнера часто недоступен — отзыв не проверяем, цепочку и срок проверяем
            custom.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;

            var ok = custom.Build(cert);
            if (!ok)
            {
                Log.Warning("[Tinkoff] TLS chain not trusted: {Status}",
                    string.Join(", ", custom.ChainStatus.Select(s => s.Status + " " + s.StatusInformation.Trim())));
            }

            return ok;
        }
    }
}
