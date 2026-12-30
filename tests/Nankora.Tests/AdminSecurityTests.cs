using Nankora.Gateway;

namespace Nankora.Tests;

public class AdminSecurityTests
{
    [Theory]
    [InlineData("webauthn-register")]
    [InlineData("CONFIGURE_TOTP")]
    [InlineData("CONFIGURE_RECOVERY_AUTHN_CODES")]
    [InlineData("delete_credential:ad000000-0000-4000-8000-000000000001")]
    public void Acoes_da_tela_chegam_ao_Keycloak(string action) =>
        Assert.Equal(action, AdminSecurity.Action(action));

    [Theory]
    [InlineData(null)]
    [InlineData("UPDATE_PASSWORD")]
    [InlineData("delete_account")]
    [InlineData("delete_credential:qualquer")]
    public void Outras_acoes_sao_ignoradas(string? action) => Assert.Null(AdminSecurity.Action(action));
}
