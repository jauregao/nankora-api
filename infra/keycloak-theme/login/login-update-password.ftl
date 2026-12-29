<#import "nk.ftl" as nk>
<@nk.page tipo="cartao">
  <h1 id="kc-page-title">Crie outra senha</h1>
  <#assign erroNova = messagesPerField.existsError('password')>
  <#assign erroRepete = messagesPerField.existsError('password-confirm')>
  <form id="kc-passwd-update-form" action="${url.loginAction}" method="post" novalidate>
    <label for="password-new">Nova senha</label>
    <input id="password-new" name="password-new" type="password" autocomplete="new-password" autofocus <#if erroNova>class="x" aria-invalid="true"</#if>>
    <#if erroNova><p class="e">${kcSanitize(messagesPerField.get('password'))?no_esc}</p><#else><p class="dica">Pelo menos 8 caracteres.</p></#if>
    <label for="password-confirm">Repita a senha</label>
    <input id="password-confirm" name="password-confirm" type="password" autocomplete="new-password" <#if erroRepete>class="x" aria-invalid="true"</#if>>
    <#if erroRepete><p class="e">${kcSanitize(messagesPerField.get('password-confirm'))?no_esc}</p></#if>
    <button class="b" type="submit" name="login">Salvar senha</button>
    <#if isAppInitiatedAction??><button class="b o" type="submit" name="cancel-aia" value="true">Cancelar</button></#if>
  </form>
</@nk.page>
