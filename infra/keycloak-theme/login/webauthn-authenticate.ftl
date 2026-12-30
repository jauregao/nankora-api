<#import "mfa.ftl" as mfa>
<@mfa.page>
  <h1 id="kc-page-title">Confirme que é você</h1>
  <p class="mudo" id="nk-texto">Use a passkey deste computador ou do celular.</p>
  <form id="webauth" action="${url.loginAction}" method="post">
    <input type="hidden" id="clientDataJSON" name="clientDataJSON">
    <input type="hidden" id="authenticatorData" name="authenticatorData">
    <input type="hidden" id="signature" name="signature">
    <input type="hidden" id="credentialId" name="credentialId">
    <input type="hidden" id="userHandle" name="userHandle">
    <input type="hidden" id="error" name="error">
  </form>
  <#if authenticators??>
    <form id="authn_select">
      <#list authenticators.authenticators as a><input type="hidden" name="authn_use_chk" value="${a.credentialId}"></#list>
    </form>
  </#if>
  <button class="b" type="button" id="authenticateWebAuthnButton" autofocus>Usar passkey</button>
  <div id="nk-outros">
    <@mfa.trocar tipo="otp" rotulo="Usar código do aplicativo" classe="b o" />
    <@mfa.trocar tipo="recovery" rotulo="Usar código de recuperação" />
  </div>
  <button class="link" type="button" id="nk-cancelar" hidden onclick="location.reload()">Cancelar</button>
  <script type="importmap">{ "imports": { "rfc4648": "${url.resourcesCommonPath}/vendor/rfc4648/rfc4648.js" } }</script>
  <script type="module">
    <#outputformat "JavaScript">
    import { authenticateByWebAuthn } from "${url.resourcesPath}/js/webauthnAuthenticate.js";
    const botao = document.getElementById('authenticateWebAuthnButton');
    botao.addEventListener('click', () => {
      botao.disabled = true;
      botao.classList.add('espera');
      botao.textContent = 'Abrindo a passkey';
      document.getElementById('nk-texto').textContent = 'Esperando o seu aparelho...';
      document.getElementById('nk-outros').hidden = true;
      document.getElementById('nk-cancelar').hidden = false;
      authenticateByWebAuthn({
        isUserIdentified: ${isUserIdentified},
        challenge: ${challenge?c},
        userVerification: ${userVerification?c},
        rpId: ${rpId?c},
        createTimeout: ${createTimeout?c},
        errmsg: ${msg("webauthn-unsupported-browser-text")?c}
      });
    }, { once: true });
    </#outputformat>
  </script>
</@mfa.page>
