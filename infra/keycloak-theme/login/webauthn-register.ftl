<#import "mfa.ftl" as mfa>
<@mfa.page>
  <h1 id="kc-page-title">Crie sua passkey</h1>
  <p class="mudo">Use o bloqueio deste computador ou do celular.</p>
  <form id="register" action="${url.loginAction}" method="post">
    <input type="hidden" id="clientDataJSON" name="clientDataJSON">
    <input type="hidden" id="attestationObject" name="attestationObject">
    <input type="hidden" id="publicKeyCredentialId" name="publicKeyCredentialId">
    <input type="hidden" id="authenticatorLabel" name="authenticatorLabel">
    <input type="hidden" id="transports" name="transports">
    <input type="hidden" id="authenticatorAttachment" name="authenticatorAttachment">
    <input type="hidden" id="error" name="error">
    <@mfa.sairDasOutras />
  </form>
  <button class="b" type="button" id="registerWebAuthn">Criar passkey</button>
  <#if !isSetRetry?has_content && isAppInitiatedAction?has_content>
    <form action="${url.loginAction}" method="post"><button class="b o" type="submit" id="cancelWebAuthnAIA" name="cancel-aia" value="true">Cancelar</button></form>
  </#if>
  <script type="importmap">{ "imports": { "rfc4648": "${url.resourcesCommonPath}/vendor/rfc4648/rfc4648.js" } }</script>
  <script type="module">
    <#outputformat "JavaScript">
    import { registerByWebAuthn } from "${url.resourcesPath}/js/webauthnRegister.js";
    document.getElementById('registerWebAuthn').addEventListener('click', () => {
      registerByWebAuthn({
        challenge: ${challenge?c},
        userid: ${userid?c},
        username: ${username?c},
        signatureAlgorithms: [<#list signatureAlgorithms as a>${a?c},</#list>],
        rpEntityName: ${rpEntityName?c},
        rpId: ${rpId?c},
        attestationConveyancePreference: ${attestationConveyancePreference?c},
        authenticatorAttachment: ${authenticatorAttachment?c},
        requireResidentKey: ${requireResidentKey?c},
        residentKey: ${residentKey?c},
        userVerificationRequirement: ${userVerificationRequirement?c},
        createTimeout: ${createTimeout?c},
        excludeCredentialIds: ${excludeCredentialIds?c},
        initLabel: ${msg("webauthn-registration-init-label")?c},
        initLabelPrompt: ${msg("webauthn-registration-init-label-prompt")?c},
        errmsg: ${msg("webauthn-unsupported-browser-text")?c}
      });
    }, { once: true });
    </#outputformat>
  </script>
</@mfa.page>
