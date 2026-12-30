<#import "mfa.ftl" as mfa>
<@mfa.page>
  <h1 id="kc-page-title">Confirme que é você</h1>
  <p class="mudo">Escolha como entrar.</p>
  <form id="kc-select-credential-form" class="lista" action="${url.loginAction}" method="post">
    <#list auth.authenticationSelections as s>
      <button class="b o" type="submit" name="authenticationExecution" value="${s.authExecId}">${msg(s.displayName)}</button>
    </#list>
  </form>
</@mfa.page>
