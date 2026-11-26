using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Saas.Agenda.Infrastructure;
using Saas.Agenda.Infrastructure.Security;

namespace Saas.Agenda.UnitTests;

public sealed class JwtPublicKeyMaterialTests
{
    private static readonly string PrivatePem;
    private static readonly string PublicPem;

    static JwtPublicKeyMaterialTests()
    {
        using var rsa = RSA.Create(2048);
        PrivatePem = rsa.ExportPkcs8PrivateKeyPem();
        PublicPem = rsa.ExportSubjectPublicKeyInfoPem();
    }

    [Fact]
    public void Create_AcceptsInlineEscapedAndFilePublicKey_AndEnforcesRs256Only()
    {
        var escaped = PublicPem
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);

        var inlineMaterial = JwtPublicKeyMaterial.Create(new JwtOptions
        {
            Issuer = "saas-identity",
            Audience = "vital-saas",
            PublicKeyPem = escaped,
        });

        var tempFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(tempFile, PublicPem);
            var fileMaterial = JwtPublicKeyMaterial.Create(new JwtOptions
            {
                Issuer = "saas-identity",
                Audience = "vital-saas",
                PublicKeyPemPath = tempFile,
            });
            Assert.Equal(inlineMaterial.ExportPublicKeyPem(), fileMaterial.ExportPublicKeyPem());
        }
        finally
        {
            File.Delete(tempFile);
        }

        var validation = inlineMaterial.CreateTokenValidationParameters();
        Assert.Equal([SecurityAlgorithms.RsaSha256], validation.ValidAlgorithms);
        Assert.True(validation.RequireSignedTokens);
        Assert.True(validation.RequireExpirationTime);
        Assert.Equal("role", validation.RoleClaimType);

        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        var now = DateTime.UtcNow;
        using var signingRsa = RSA.Create();
        signingRsa.ImportFromPem(PrivatePem);
        var creds = new SigningCredentials(
            new RsaSecurityKey(signingRsa.ExportParameters(true)),
            SecurityAlgorithms.RsaSha256);

        var rs256Token = handler.WriteToken(new JwtSecurityToken(
            issuer: "saas-identity",
            audience: "vital-saas",
            claims: [new Claim("sub", Guid.NewGuid().ToString()), new Claim("role", "ADMIN_CLINICA"), new Claim("tenant_id", Guid.NewGuid().ToString())],
            notBefore: now.AddSeconds(-5),
            expires: now.AddMinutes(15),
            signingCredentials: creds));

        var principal = handler.ValidateToken(rs256Token, validation, out var validatedToken);
        Assert.Equal(SecurityAlgorithms.RsaSha256, ((JwtSecurityToken)validatedToken).Header.Alg);
        Assert.Equal("ADMIN_CLINICA", principal.FindFirst("role")?.Value);

        // HS256 (incluyendo alg confusion usando PublicKeyPem como secreto HMAC) debe rechazarse.
        var hs256Creds = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(PublicPem)),
            SecurityAlgorithms.HmacSha256);
        var hs256Token = handler.WriteToken(new JwtSecurityToken(
            issuer: "saas-identity",
            audience: "vital-saas",
            claims: [new Claim("sub", Guid.NewGuid().ToString()), new Claim("role", "ADMIN_CLINICA")],
            notBefore: now.AddSeconds(-5),
            expires: now.AddMinutes(15),
            signingCredentials: hs256Creds));
        Assert.ThrowsAny<SecurityTokenException>(() => handler.ValidateToken(hs256Token, validation, out _));

        // alg: none debe rechazarse.
        var parts = rs256Token.Split('.');
        var noneHeader = Base64UrlEncoder.Encode("""{"alg":"none","typ":"JWT"}""");
        Assert.ThrowsAny<SecurityTokenException>(() =>
            handler.ValidateToken($"{noneHeader}.{parts[1]}.", validation, out _));
    }

    [Fact]
    public void Create_RejectsPrivateKeys_WeakRsaKeys_ConflictingSources_AndMissingPem()
    {
        Assert.Throws<InvalidOperationException>(() => JwtPublicKeyMaterial.Create(new JwtOptions()));

        Assert.Throws<InvalidOperationException>(() => JwtPublicKeyMaterial.Create(new JwtOptions
        {
            PublicKeyPem = PublicPem,
            PublicKeyPemPath = "/tmp/nonexistent.pem",
        }));

        Assert.Throws<InvalidOperationException>(() => JwtPublicKeyMaterial.Create(new JwtOptions
        {
            PublicKeyPem = PrivatePem,
        }));

        using var weakRsa = RSA.Create(1024);
        Assert.Throws<InvalidOperationException>(() => JwtPublicKeyMaterial.Create(new JwtOptions
        {
            PublicKeyPem = weakRsa.ExportSubjectPublicKeyInfoPem(),
        }));
    }

    [Fact]
    public void AddAgendaInfrastructure_FailsClosedOnLegacyHs256SigningKeyOrPrivateKey()
    {
        var hsConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:SigningKey"] = "LegacySecretKeyThatMustBeRejected_32Bytes!",
                ["Jwt:PublicKeyPem"] = PublicPem,
            })
            .Build();

        Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddAgendaInfrastructure(hsConfig));

        var privateConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:PrivateKeyPem"] = PrivatePem,
                ["Jwt:PublicKeyPem"] = PublicPem,
            })
            .Build();

        Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddAgendaInfrastructure(privateConfig));
    }
}
