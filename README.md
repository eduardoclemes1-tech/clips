# Clips 📋

<div align="center">

[![Release](https://img.shields.io/github/v/release/eduardoclemes1-tech/clips?color=0078D4&label=Release)](https://github.com/eduardoclemes1-tech/clips/releases/latest)
[![Build](https://github.com/eduardoclemes1-tech/clips/actions/workflows/build-windows.yml/badge.svg)](https://github.com/eduardoclemes1-tech/clips/actions/workflows/build-windows.yml)
![License](https://img.shields.io/badge/license-MIT-green.svg)
![.NET 8](https://img.shields.io/badge/.NET_8-WPF_Native-512BD4?logo=dotnet&logoColor=white)
![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6?logo=windows&logoColor=white)
![SQLite](https://img.shields.io/badge/Storage-SQLite_Local-003B57?logo=sqlite&logoColor=white)

**Gerenciador inteligente de área de transferência (clipboard) e snippets 100% nativo para Windows 10 e Windows 11, desenvolvido em C# + WPF (.NET 8) com vidro fosco Acrylic real, aceleração por GPU e 0% de CPU em segundo plano.**

</div>

## ⬇️ Download para Windows

Escolha a opção que preferir (sempre baixa a versão mais recente):

- 👉 **[Baixar Clips.exe (recomendado — 1 clique, sem instalar nada)](https://github.com/eduardoclemes1-tech/clips/releases/latest/download/Clips.exe)**
- 📦 **[Baixar Clips-Windows.zip](https://github.com/eduardoclemes1-tech/clips/releases/latest/download/Clips-Windows.zip)**
- 📋 [Ver todas as versões (Releases)](https://github.com/eduardoclemes1-tech/clips/releases)

## ✨ Funcionalidades

- **Visual nativo Windows 11 (Acrylic + GPU 60/144Hz):** vidro fosco real que desfoca o fundo atrás do painel, cantos retos/quadrados e **cor automática sincronizada com o tema do seu Windows ao vivo**, no mesmo padrão do [Mixers](https://github.com/eduardoclemes1-tech/mixers).
- **Captura nativa sem polling (`WM_CLIPBOARDUPDATE`):** escuta eventos do Windows apenas no instante exato do `Ctrl + C` — zero impacto em jogos ou bateria.
- **Histórico persistente em SQLite:** textos, links, trechos de código, cores (`HEX`/`RGB` com preview visual) e imagens/prints ficam salvos localmente em `%AppData%\Clips\clips.db` e não somem ao reiniciar o PC.
- **100% operável pelo teclado:**
  - `Alt + V` (configurável) abre o flyout perto do cursor já com a busca focada.
  - `↑` / `↓` navega nos cards.
  - `Enter` fecha e **cola automaticamente** na janela anterior.
  - `Shift + Enter` cola **texto puro (sem formatação)**.
  - `Ctrl + P` fixa ou desafixa um item como snippet permanente.
  - `Delete` remove o item selecionado.
- **Ícone real do app de origem:** identifica de qual programa o item foi copiado (Chrome, VS Code, Discord, etc.) e extrai automaticamente o ícone oficial do `.exe`.
- **Snippets fixos & Transformações em 1 clique:** crie snippets permanentes e aplique ações rápidas em qualquer texto copiado (`MAIÚSCULA`, `minúscula`, `Title Case`, formatar `JSON`, limpar `?utm_...` de links, extrair apenas números de CPF/CNPJ/telefone).
- **OCR nativo offline em imagens:** extrai texto diretamente de prints copiados usando o motor `Windows.Media.Ocr` do próprio Windows (100% offline e gratuito).
- **Privacidade automática:** respeita flags de proteção do Windows e ignora cópias de gerenciadores de senha (Bitwarden, 1Password, KeePass, etc.), além de oferecer atalho global para pausar/retomar a captura com aviso discreto no OSD.
- **Segundo plano & Auto-Update em 1 clique:** atualiza automaticamente direto pelo GitHub Releases.

<details>
<summary>🛠️ Para desenvolvedores (compilar localmente com .NET 8)</summary>

```powershell
git clone https://github.com/eduardoclemes1-tech/clips.git
cd clips
dotnet build ClipsWpf/Clips.csproj
```

Para gerar `dist\Clips.exe`, execute `build_windows.bat`.

</details>

## 📄 Licença

Distribuído sob a licença **MIT**. Veja o arquivo [`LICENSE`](LICENSE) para mais detalhes.
