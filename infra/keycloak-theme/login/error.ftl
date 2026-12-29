<#import "nk.ftl" as nk>
<#assign aviso = (message.summary)!''>
<#assign venceu = [msg("expiredActionMessage"), msg("expiredActionTokenNoSessionMessage"), msg("expiredActionTokenSessionExistsMessage"), msg("expiredCodeMessage")]?seq_contains(aviso)>
<@nk.page tipo="centro">
  <#if venceu>
    <@nk.pena titulo="Esse link venceu">
      <p>Ele vale por pouco tempo. Peça outro e use o mais recente.</p>
      <a class="b" href="${properties.appUrl}/login">Mandar novo link</a>
    </@nk.pena>
  <#else>
    <@nk.pena titulo="Algo deu errado">
      <p>${kcSanitize(aviso)?no_esc}</p>
      <a class="b o" href="${properties.appUrl}/login">Voltar para entrar</a>
    </@nk.pena>
  </#if>
</@nk.page>
