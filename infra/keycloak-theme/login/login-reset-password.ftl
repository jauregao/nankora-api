<#import "nk.ftl" as nk>
<@nk.page tipo="cartao">
  <h1 id="kc-page-title">Esqueceu a senha?</h1>
  <p class="texto">Diga seu e-mail. Mandamos um link para você criar outra.</p>
  <form id="kc-reset-password-form" action="${url.loginAction}" method="post">
    <label for="username">E-mail</label>
    <input id="username" name="username" type="email" autocomplete="username" placeholder="voce@estudio.com" value="${(auth.attemptedUsername)!''}" required <#if messagesPerField.existsError('username')>class="x" aria-invalid="true"</#if>>
    <#if messagesPerField.existsError('username')><p class="e">${kcSanitize(messagesPerField.get('username'))?no_esc}</p></#if>
    <button class="b" type="submit">Enviar link</button>
  </form>
  <p class="centro"><a href="${url.loginUrl}">Voltar para entrar</a></p>
  <script>
    document.getElementById('kc-reset-password-form').addEventListener('submit', () =>
      sessionStorage.setItem('nk-enviado', document.getElementById('username').value));
  </script>
</@nk.page>
