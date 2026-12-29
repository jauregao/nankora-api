<#import "nk.ftl" as nk>
<@nk.page tipo="centro">
  <@nk.pena titulo="Confirme seu e-mail">
    <#assign endereco = verifyEmail!(user.email)!''>
    <p class="grande"><span>Mandamos um link para </span><b>${endereco}</b><span class="so-computador">.</span></p>
    <p class="grande segunda">Abra o e-mail e toque em "Confirmar".</p>
    <a class="b o" href="${url.loginAction}">Reenviar e-mail</a>
    <p class="mudo">Não chegou? Veja o spam. <a href="${url.loginRestartFlowUrl}">Usar outro e-mail</a></p>
  </@nk.pena>
</@nk.page>
