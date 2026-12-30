<#import "mfa.ftl" as mfa>
<@mfa.page>
  <h1 id="kc-page-title">Recuperação</h1>
  <#if messagesPerField.existsError('recoveryCodeInput')>
    <p class="erro" role="alert">Esse código não confere. Cada código funciona uma vez.</p>
  <#else>
    <p class="mudo">Cada código funciona uma vez.</p>
  </#if>
  <form id="kc-recovery-code-login-form" action="${url.loginAction}" method="post" novalidate>
    <label for="recoveryCodeInput">Código nº ${recoveryAuthnCodesInputBean.codeNumber?c}</label>
    <input id="recoveryCodeInput" name="recoveryCodeInput" type="text" autocomplete="one-time-code" autofocus>
    <button class="b" type="submit" id="kc-login" name="login">Entrar</button>
  </form>
  <#if mfa.outro('passkey')?has_content>
    <@mfa.trocar tipo="passkey" rotulo="Voltar" />
  <#else>
    <@mfa.trocar tipo="otp" rotulo="Voltar" />
  </#if>
</@mfa.page>
