<#import "mfa.ftl" as mfa>
<@mfa.page>
  <h1 id="kc-page-title">Não deu certo</h1>
  <p class="erro" role="alert">A passkey foi cancelada ou o aparelho não respondeu.</p>
  <form id="kc-error-credential-form" action="${url.loginAction}" method="post">
    <input type="hidden" name="authenticationExecution" value="${execution}">
    <input type="hidden" name="isSetRetry" value="retry">
    <button class="b" type="submit" id="kc-try-again" name="try-again">Tentar de novo</button>
  </form>
  <@mfa.trocar tipo="otp" rotulo="Usar código do aplicativo" classe="b o" />
  <#if isAppInitiatedAction??>
    <form action="${url.loginAction}" method="post"><button class="b o" type="submit" name="cancel-aia" value="true">Cancelar</button></form>
  </#if>
</@mfa.page>
