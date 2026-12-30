<#import "mfa.ftl" as mfa>
<@mfa.page>
  <h1 id="kc-page-title">Ligue o aplicativo autenticador</h1>
  <#if mode?? && mode == "manual">
    <p class="mudo">Digite esta chave no aplicativo (${totp.policy.digits} números, a cada ${totp.policy.period} segundos).</p>
    <code class="chave" id="kc-totp-secret-key">${totp.totpSecretEncoded}</code>
    <p class="centro"><a href="${totp.qrUrl}" id="mode-barcode">Mostrar o QR code</a></p>
  <#else>
    <p class="mudo">Abra o aplicativo e aponte a câmera para o código.</p>
    <img class="qr" id="kc-totp-secret-qr-code" src="data:image/png;base64, ${totp.totpSecretQrCode}" alt="QR code do autenticador">
    <p class="centro"><a href="${totp.manualUrl}" id="mode-manual">Não consigo ler o QR code</a></p>
  </#if>
  <form id="kc-totp-settings-form" action="${url.loginAction}" method="post" novalidate>
    <label for="totp">Código de 6 números</label>
    <input id="totp" name="totp" type="text" inputmode="numeric" maxlength="6" autocomplete="one-time-code">
    <#if messagesPerField.existsError('totp')><p class="e">${kcSanitize(messagesPerField.get('totp'))?no_esc}</p></#if>
    <label for="userLabel">Nome deste aparelho</label>
    <input id="userLabel" name="userLabel" type="text" autocomplete="off" placeholder="Meu celular">
    <#if messagesPerField.existsError('userLabel')><p class="e">${kcSanitize(messagesPerField.get('userLabel'))?no_esc}</p></#if>
    <input type="hidden" id="totpSecret" name="totpSecret" value="${totp.totpSecret}">
    <#if mode??><input type="hidden" id="mode" name="mode" value="${mode}"></#if>
    <@mfa.sairDasOutras />
    <button class="b" type="submit" id="saveTOTPBtn">Ativar</button>
    <#if isAppInitiatedAction??><button class="b o" type="submit" id="cancelTOTPBtn" name="cancel-aia" value="true">Cancelar</button></#if>
  </form>
</@mfa.page>
