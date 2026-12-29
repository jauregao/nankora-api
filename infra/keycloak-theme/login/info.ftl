<#import "nk.ftl" as nk>
<#assign aviso = (message.summary)!''>
<#assign destino = pageRedirectUri?has_content?then(pageRedirectUri!'', actionUri?has_content?then(actionUri!'', (client.baseUrl)!(properties.appUrl + '/login')))>
<@nk.page tipo="centro">
  <#if messageHeader?? && msg(messageHeader!"") == msg("confirmEmailAddressVerificationHeader")>
    <@nk.pena titulo="Confirme seu e-mail">
      <p>Toque no botão para confirmar que o endereço é seu.</p>
      <a class="b" href="${destino}">Confirmar</a>
    </@nk.pena>
  <#elseif aviso == msg("emailVerifiedMessage") || aviso == msg("emailVerifiedAlreadyMessage")>
    <@nk.pena titulo="E-mail confirmado">
      <p>Agora conte como você trabalha. Dá pra parar e continuar depois.</p>
      <a class="b" href="${destino}">Começar</a>
      <p class="mudo">Leva uns 15 minutos</p>
    </@nk.pena>
  <#else>
    <@nk.pena titulo=(messageHeader??)?then(msg(messageHeader!''), "Falta pouco")>
      <p>${kcSanitize(aviso)?no_esc}</p>
      <#if !(skipLink??)><a class="b" href="${destino}">Continuar</a></#if>
    </@nk.pena>
  </#if>
</@nk.page>
