<#import "mfa.ftl" as mfa>
<@mfa.page>
  <h1 id="kc-page-title">Remover ${credentialLabel}?</h1>
  <p class="mudo">Deixa de servir para entrar. Os outros métodos continuam valendo.</p>
  <form action="${url.loginAction}" method="post">
    <button class="b" type="submit" name="accept" id="kc-accept" value="yes">Remover</button>
    <button class="b o" type="submit" name="cancel-aia" id="kc-decline" value="true">Voltar</button>
  </form>
</@mfa.page>
