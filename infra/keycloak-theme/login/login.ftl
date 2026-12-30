<#import "nk.ftl" as nk>
<#assign aviso = (message?has_content)?then(message.summary, "")>
<#assign falhaGoogle = [msg("identityProviderUnexpectedErrorMessage"), msg("couldNotSendAuthenticationRequestMessage"), msg("couldNotObtainTokenMessage"), msg("unexpectedErrorHandlingResponseMessage")]?seq_contains(aviso)>
<#assign erro = messagesPerField.existsError('username','password')>
<#assign google = (social?? && social.providers?? && social.providers?has_content)?then(social.providers[0].loginUrl, "")>
<#if aviso == msg("emailSentMessage")>
<@nk.page tipo="centro">
  <@nk.pena titulo="Olhe seu e-mail">
    <p>Se houver conta com <b id="nk-enviado">o e-mail informado</b>, o link chega em instantes.</p>
    <a class="b o" href="${url.loginUrl}">Voltar para entrar</a>
  </@nk.pena>
  <script>
    const enviado = sessionStorage.getItem('nk-enviado');
    if (enviado) document.getElementById('nk-enviado').textContent = enviado;
  </script>
</@nk.page>
<#elseif realm.name == 'nankora-admin'>
<@nk.page tipo="admin">
  <h1 id="kc-page-title">Entrar</h1>
  <#if erro>
    <div class="alerta" role="alert">${kcSanitize(messagesPerField.getFirstError('username','password'))?no_esc}</div>
  <#else>
    <p class="mudo">Senha primeiro. O segundo fator vem depois.</p>
    <#if aviso?has_content><div class="alerta ${(message.type == 'error')?then('', 'neutro')}" role="status">${kcSanitize(aviso)?no_esc}</div></#if>
  </#if>
  <form id="kc-form-login" action="${url.loginAction}" method="post" novalidate>
    <label for="username">E-mail</label>
    <input id="username" name="username" type="email" autocomplete="username" placeholder="voce@nankora.app" value="${(login.username)!''}" <#if erro>aria-invalid="true"</#if>>
    <label for="password">Senha</label>
    <input id="password" name="password" type="password" autocomplete="current-password" <#if erro>class="x" aria-invalid="true" autofocus</#if>>
    <input type="hidden" name="credentialId" <#if (auth.selectedCredential)?has_content>value="${auth.selectedCredential}"</#if>>
    <button class="b" type="submit" id="kc-login" name="login">Continuar</button>
  </form>
  <p class="nota">Sem cadastro, sem Google e sem recuperação por e-mail.</p>
</@nk.page>
<#else>
<@nk.page tipo="entrar">
  <h1 id="kc-page-title">Entrar</h1>
  <#if erro || falhaGoogle>
    <div class="alerta" role="alert">${falhaGoogle?then("O Google não respondeu. Tente de novo ou entre com e-mail e senha.", kcSanitize(messagesPerField.getFirstError('username','password'))?no_esc)}</div>
  <#else>
    <p class="sub">Área do tatuador</p>
    <#if aviso?has_content><div class="alerta ${(message.type == 'error')?then('', 'neutro')}" role="status">${kcSanitize(aviso)?no_esc}</div></#if>
    <#if google?has_content>
      <@nk.google href=google />
      <div class="ou">ou</div>
    </#if>
  </#if>
  <form id="kc-form-login" action="${url.loginAction}" method="post" novalidate>
    <label for="username" class="primeiro">E-mail</label>
    <input id="username" name="username" type="email" autocomplete="username" placeholder="voce@estudio.com" value="${(login.username)!''}" <#if erro>aria-invalid="true"</#if>>
    <div class="rotulo">
      <label for="password">Senha</label>
      <#if realm.resetPasswordAllowed && !erro && !falhaGoogle><a class="esqueci" href="${url.loginResetCredentialsUrl}">Esqueci a senha</a></#if>
    </div>
    <input id="password" name="password" type="password" autocomplete="current-password" placeholder="Sua senha" <#if erro>class="x" aria-invalid="true" autofocus</#if>>
    <input type="hidden" name="credentialId" <#if (auth.selectedCredential)?has_content>value="${auth.selectedCredential}"</#if>>
    <button class="b" type="submit" id="kc-login" name="login">Entrar</button>
  </form>
  <#if falhaGoogle && google?has_content>
    <@nk.google href=google rotulo="Tentar com Google" classe="b o" />
  </#if>
  <#if erro && realm.resetPasswordAllowed>
    <p class="centro"><a href="${url.loginResetCredentialsUrl}">Esqueci a senha</a></p>
  <#elseif !falhaGoogle && realm.registrationAllowed && !registrationDisabled??>
    <p class="centro">Ainda não tem conta? <a class="forte" href="${url.registrationUrl}">Criar conta</a></p>
  </#if>
  <script>
    // Veio do "Entrar com Google" da tela de cadastro.
    const botao = document.getElementById('social-google');
    if (botao && sessionStorage.getItem('nk-google')) { sessionStorage.removeItem('nk-google'); botao.click(); }
  </script>
</@nk.page>
</#if>
