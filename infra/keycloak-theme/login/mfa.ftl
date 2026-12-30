<#-- Telas de segundo fator (quadro F1 do desenho). Valem para o admin e para as contas do site. -->
<#import "nk.ftl" as nk>
<#assign admin = realm.name == 'nankora-admin'>

<#macro page><@nk.page tipo=admin?then('admin', 'cartao')><#nested></@nk.page></#macro>

<#-- Outro jeito de entrar oferecido neste passo: passkey, otp ou recovery. -->
<#function outro tipo>
  <#if auth?? && auth.authenticationSelections??>
    <#list auth.authenticationSelections as s>
      <#if (tipo == 'passkey' && s.displayName?contains('webauthn')) || (tipo == 'otp' && s.displayName?starts_with('otp')) || (tipo == 'recovery' && s.displayName?contains('recovery'))>
        <#return s.authExecId>
      </#if>
    </#list>
  </#if>
  <#return "">
</#function>

<#macro trocar tipo rotulo classe="link">
  <#local id = outro(tipo)>
  <#if id?has_content>
    <form action="${url.loginAction}" method="post">
      <button type="submit" class="${classe}" name="authenticationExecution" value="${id}">${rotulo}</button>
    </form>
  </#if>
</#macro>

<#macro sairDasOutras>
  <label class="aceite"><input type="checkbox" name="logout-sessions" value="on" checked> Sair dos outros aparelhos</label>
</#macro>
