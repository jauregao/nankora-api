<#import "mfa.ftl" as mfa>
<@mfa.page>
  <h1 id="kc-page-title">Códigos de recuperação</h1>
  <p class="mudo">Guarde fora do computador. Eles aparecem uma vez só.</p>
  <ol class="codigos" id="kc-recovery-codes-list">
    <#list recoveryAuthnCodesConfigBean.generatedRecoveryAuthnCodesList as code>
      <li>${code[0..3]}-${code[4..7]}-${code[8..]}</li>
    </#list>
  </ol>
  <button class="b o" type="button" id="copyRecoveryCodes">Copiar</button>
  <button class="b o" type="button" id="downloadRecoveryCodes">Baixar</button>
  <form id="kc-recovery-codes-settings-form" action="${url.loginAction}" method="post">
    <input type="hidden" name="generatedRecoveryAuthnCodes" value="${recoveryAuthnCodesConfigBean.generatedRecoveryAuthnCodesAsString}">
    <input type="hidden" name="generatedAt" value="${recoveryAuthnCodesConfigBean.generatedAt?c}">
    <input type="hidden" id="userLabel" name="userLabel" value="Códigos de recuperação">
    <label class="aceite"><input type="checkbox" id="kcRecoveryCodesConfirmationCheck" onchange="document.getElementById('saveRecoveryAuthnCodesBtn').disabled = !this.checked"> Já guardei os códigos</label>
    <@mfa.sairDasOutras />
    <button class="b" type="submit" id="saveRecoveryAuthnCodesBtn" disabled>Concluir</button>
    <#if isAppInitiatedAction??><button class="b o" type="submit" id="cancelRecoveryAuthnCodesBtn" name="cancel-aia" value="true">Cancelar</button></#if>
  </form>
  <script>
    const texto = () => [...document.querySelectorAll('#kc-recovery-codes-list li')].map(li => li.textContent).join('\n');
    document.getElementById('copyRecoveryCodes').addEventListener('click', () => navigator.clipboard.writeText(texto()));
    document.getElementById('downloadRecoveryCodes').addEventListener('click', () => {
      const a = document.createElement('a');
      a.href = 'data:text/plain;charset=utf-8,' + encodeURIComponent(texto());
      a.download = 'nankora-codigos-de-recuperacao.txt';
      a.click();
    });
  </script>
</@mfa.page>
