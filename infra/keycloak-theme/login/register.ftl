<#import "nk.ftl" as nk>
<#assign erroEmail = messagesPerField.existsError('email','username')>
<#assign erroSenha = messagesPerField.existsError('password','password-confirm')>
<#assign temErro = messagesPerField.existsError('firstName','email','username','password','password-confirm','termsAccepted')>
<@nk.page tipo="cadastro">
  <h1 id="kc-page-title">Criar conta</h1>
  <#if !temErro>
    <p class="sub"><span class="so-computador">Para quem tatua. Cliente pede orçamento pelo link do tatuador.</span><span class="so-celular">Para quem tatua.</span></p>
    <#if message?has_content><div class="alerta" role="alert">${kcSanitize(message.summary)?no_esc}</div></#if>
    <div class="antes">
      <@nk.google href=url.loginUrl id="nk-google-cadastro" />
      <div class="ou">ou</div>
    </div>
  </#if>
  <form id="kc-register-form" action="${url.registrationAction}" method="post" novalidate>
    <label for="firstName">Seu nome</label>
    <input id="firstName" name="firstName" autocomplete="given-name" placeholder="Como o cliente te chama" value="${(register.formData.firstName)!''}" <#if messagesPerField.existsError('firstName')>class="x" aria-invalid="true"</#if>>
    <#if messagesPerField.existsError('firstName')><p class="e">${kcSanitize(messagesPerField.get('firstName'))?no_esc}</p></#if>

    <label for="email">E-mail</label>
    <input id="email" name="email" type="email" autocomplete="email" placeholder="voce@estudio.com" value="${(register.formData.email)!''}" <#if erroEmail>class="x" aria-invalid="true"</#if>>
    <#if erroEmail>
      <#assign erroDoEmail = messagesPerField.getFirstError('email','username')>
      <p class="e">${kcSanitize(erroDoEmail)?no_esc}<#if erroDoEmail == msg("emailExistsMessage")> <a href="${url.loginUrl}">Entrar</a></#if></p>
    </#if>

    <label for="password">Senha</label>
    <input id="password" name="password" type="password" autocomplete="new-password" placeholder="Crie uma senha" <#if erroSenha>class="x" aria-invalid="true"</#if>>
    <input type="hidden" id="password-confirm" name="password-confirm">
    <#if erroSenha>
      <p class="e" id="nk-erro-senha">${kcSanitize(messagesPerField.getFirstError('password','password-confirm'))?no_esc}</p>
    <#else>
      <p class="dica" id="nk-erro-senha">Pelo menos 8 caracteres.</p>
    </#if>

    <label class="aceite">
      <input type="checkbox" id="termsAccepted" name="termsAccepted">
      <span>Li e aceito os <a href="${properties.appUrl}/termos" target="_blank" rel="noopener">Termos de uso</a> e a <a href="${properties.appUrl}/privacidade" target="_blank" rel="noopener">Privacidade</a></span>
    </label>
    <#if messagesPerField.existsError('termsAccepted')><p class="e">${kcSanitize(messagesPerField.get('termsAccepted'))?no_esc}</p></#if>

    <button class="b" type="submit" id="kc-submit">Criar minha conta</button>
  </form>
  <p class="centro">Já tem conta? <a class="forte" href="${url.loginUrl}">Entrar</a></p>
  <script>
    const formulario = document.getElementById('kc-register-form');
    const senha = document.getElementById('password');
    formulario.addEventListener('submit', (evento) => {
      const aviso = document.getElementById('nk-erro-senha');
      const faltam = 8 - senha.value.length;
      if (faltam > 0) {
        evento.preventDefault();
        aviso.className = 'e';
        aviso.textContent = faltam === 1 ? 'Falta 1 caractere.' : 'Faltam ' + faltam + ' caracteres.';
        senha.classList.add('x');
        senha.setAttribute('aria-invalid', 'true');
        senha.focus();
        return;
      }
      document.getElementById('password-confirm').value = senha.value;
      document.body.classList.add('enviando');
      const enviar = document.getElementById('kc-submit');
      enviar.disabled = true;
      enviar.innerHTML = '<svg width="20" height="20" viewBox="0 0 20 20" aria-hidden="true"><circle cx="10" cy="10" r="7" fill="none" stroke="#0B0A0A" stroke-width="3" stroke-dasharray="30 14"/></svg>Criando conta';
    });
    // O Keycloak só mostra o Google na tela de entrar: vamos até lá e seguimos sozinhos.
    document.getElementById('nk-google-cadastro')?.addEventListener('click', () => sessionStorage.setItem('nk-google', '1'));
  </script>
</@nk.page>
