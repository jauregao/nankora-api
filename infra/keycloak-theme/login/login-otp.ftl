<#import "mfa.ftl" as mfa>
<@mfa.page>
  <#assign errado = messagesPerField.existsError('totp')>
  <h1 id="kc-page-title">Código de 6 números</h1>
  <#if errado>
    <p class="erro" role="alert">Esse código não vale mais. Digite o que aparece agora.</p>
  <#else>
    <p class="mudo">Abra o aplicativo autenticador.</p>
  </#if>
  <form id="kc-otp-login-form" action="${url.loginAction}" method="post" novalidate>
    <#if otpLogin.userOtpCredentials?size gt 1>
      <#list otpLogin.userOtpCredentials as c>
        <label class="aceite"><input type="radio" name="selectedCredentialId" value="${c.id}" <#if c.id == otpLogin.selectedCredentialId>checked</#if>> ${c.userLabel}</label>
      </#list>
    </#if>
    <div class="codigo">
      <#list 0..5 as n><i aria-hidden="true"></i></#list>
      <input id="otp" name="otp" type="text" inputmode="numeric" maxlength="6" autocomplete="one-time-code" aria-label="Código de 6 números" autofocus <#if errado>aria-invalid="true"</#if>>
    </div>
    <button class="b" type="submit" id="kc-login" name="login">Entrar</button>
  </form>
  <#if errado && mfa.outro('recovery')?has_content>
    <@mfa.trocar tipo="recovery" rotulo="Usar código de recuperação" />
  <#elseif mfa.outro('passkey')?has_content>
    <@mfa.trocar tipo="passkey" rotulo="Voltar para a passkey" />
  <#else>
    <@mfa.trocar tipo="recovery" rotulo="Usar código de recuperação" />
  </#if>
  <script>
    const campo = document.getElementById('otp');
    const casas = [...document.querySelectorAll('.codigo i')];
    const pintar = () => casas.forEach((casa, n) => {
      casa.textContent = campo.value[n] ?? '';
      casa.classList.toggle('a', n === Math.min(campo.value.length, 5));
    });
    campo.addEventListener('input', pintar);
    pintar();
  </script>
</@mfa.page>
