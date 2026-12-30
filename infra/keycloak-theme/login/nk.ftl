<#-- Telas de conta do Nankora, copiadas do desenho (grupo A). Não usa o PatternFly. -->
<#macro page tipo>
<!DOCTYPE html>
<html lang="pt-BR">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <meta name="color-scheme" content="dark">
  <title>Nankora</title>
  <link rel="icon" href="${url.resourcesPath}/img/simbolo.svg">
  <link rel="stylesheet" href="${url.resourcesPath}/css/nk.css">
</head>
<body data-page-id="login-${pageId!}" class="nk-${tipo}">
  <#if tipo == "entrar">
    <aside class="lado">
      <img class="logo" src="${url.resourcesPath}/img/logo.svg" alt="Nankora">
      <img class="arte" src="${url.resourcesPath}/img/simbolo.svg" alt="">
      <p class="frase">Sem vaga por direct</p>
    </aside>
  <#elseif tipo == "cadastro">
    <aside class="lado">
      <img class="logo" src="${url.resourcesPath}/img/logo.svg" alt="Nankora">
      <h2>Depois de criar a conta</h2>
      <div class="passo"><b>1</b><div>Confirme o e-mail pelo link que enviamos.</div></div>
      <div class="passo"><b>2</b><div>Conte como você trabalha: preços, horários, políticas e chave Pix. Dá pra salvar e continuar depois.</div></div>
      <div class="passo"><b>3</b><div>Sua página vai ao ar e os pedidos começam a chegar.</div></div>
    </aside>
  <#elseif tipo == "cartao" || tipo == "centro">
    <header class="topo"><img class="logo" src="${url.resourcesPath}/img/logo.svg" alt="Nankora"></header>
  </#if>
  <main>
    <#if tipo == "admin">
      <div class="marca"><img src="${url.resourcesPath}/img/logo.svg" alt="Nankora"><span class="selo">ADMIN</span></div>
    </#if>
    <div class="caixa">
      <#if tipo != "admin"><img class="logo logo-celular" src="${url.resourcesPath}/img/logo.svg" alt="Nankora"></#if>
      <#nested>
    </div>
  </main>
</body>
</html>
</#macro>

<#macro google href rotulo="Entrar com Google" classe="b g" id="social-google">
  <a id="${id}" class="${classe}" href="${href}"><#if classe == "b g"><img src="${url.resourcesPath}/img/google.svg" alt=""></#if>${rotulo}</a>
</#macro>

<#macro pena titulo>
  <div class="pena">
    <img src="${url.resourcesPath}/img/simbolo.svg" alt="">
    <h1 id="kc-page-title">${titulo}</h1>
    <#nested>
  </div>
</#macro>
