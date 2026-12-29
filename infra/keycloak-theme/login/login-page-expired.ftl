<#import "nk.ftl" as nk>
<@nk.page tipo="centro">
  <@nk.pena titulo="A página venceu">
    <p>Ela ficou aberta por muito tempo.</p>
    <a id="loginContinueLink" class="b" href="${url.loginAction}">Continuar de onde parou</a>
    <a id="loginRestartLink" class="b o" href="${url.loginRestartFlowUrl}">Começar de novo</a>
  </@nk.pena>
</@nk.page>
