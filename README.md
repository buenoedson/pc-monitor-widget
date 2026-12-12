# PC Monitor Widget

Widget desktop nativo para Windows 10/11 em **C# 12 (.NET 8 + WPF)** para telemetria de hardware em tempo real, visualização histórica de uso/temperaturas, gerenciamento rápido de processos e inventário técnico do sistema — com **zero dependências NuGet externas**.

---

## Funcionalidades

- **CPU:** nome do processador, clock efetivo em GHz (`CallNtPowerInformation` + PDH), contagem de núcleos físicos e threads lógicas, uso global (`%`), sparkline histórico, mini-barras por thread lógica, temperatura com gráfico histórico (`mín–máx`) e **Top 5 processos por CPU**.
- **GPU:** uso (`%`), VRAM utilizada/total em GB (via `nvidia-smi` quando disponível), sparkline histórico, gráfico térmico dedicado e **Top 5 processos por GPU** (utilização `%` + VRAM dedicada via PDH).
- **RAM:** memória utilizada/total em GB, percentual ocupado (`GlobalMemoryStatusEx`) e **Top 5 processos por `WorkingSet64`**.
- **Discos Físicos:** detecção automática de unidades montadas (`SSD`, `HD` ou `DISK`), percentual de ocupação, taxa de leitura (`L`) e gravação (`G`) por `PhysicalDriveN` via PDH e temperatura individual com gráfico histórico (LHM ou `IOCTL_STORAGE_QUERY_PROPERTY`).
- **Disco I/O:** taxa agregada de leitura/gravação e **Top 5 processos por I/O de disco** (PDH).
- **Rede:** taxas globais de download (`↓`) e upload (`↑`) em IPv4/IPv6 (`NetworkInterface.GetIPStatistics()`), sparkline histórico e **Top 5 processos por atividade de rede (estimativa)** cruzando conexões TCP `ESTABLISHED` e endpoints UDP IPv4/IPv6 com delta de `IO_COUNTERS.OtherTransferCount`.
- **Temperaturas:** cabeçalho com resumo e sparkline térmico agregado (faixa `20..100 °C`, expansível dinamicamente para picos, com linhas de referência em `55 °C` e `75 °C`) além de gráficos históricos individuais por sensor (CPU, GPU, Discos e Placa-mãe).
- **Especificações de Hardware (`ⓘ`):** janela dedicada com coleta assíncrona híbrida (PowerShell CIM/Storage/`WmiMonitorID` + Registro, `nvidia-smi`, `GlobalMemoryStatusEx`, `DriveInfo` e `NetworkInterface`) exibindo Processador, GPU, Placa-mãe & BIOS, Memória RAM (resumo e módulos), Armazenamento, Rede, Monitores (EDID), Áudio e Sistema, com cache em sessão, atualização manual (`↻`), cópia em texto (`Copiar`) e fechamento via `Esc`.
- **Controles de Janela e Processos:**
  - Barra de título customizada arrastável, minimizar (`—`), fixar no topo (`📌` / `Topmost`), fechar (`✕`) e menu de contexto (botão direito na barra de título) para ativar/desativar **Iniciar com o Windows**.
  - Redimensionamento livre em 8 direções pelas bordas/cantos e alça visual no canto inferior direito.
  - Finalização de processos pelo botão direito em qualquer lista Top 5 (tenta fechamento gracioso via `CloseMainWindow` com espera de `1500 ms` e aplica fallback `Kill`, exibindo feedback por `4 s` no rodapé).

---

## Hierarquia de Sensores Térmicos (Sem Privilégio de Administrador)

1. **LibreHardwareMonitor (LHM):** consulta local em `http://127.0.0.1:<LHM_PORT>/data.json` (com *backoff* automático de `5 s` quando offline).
2. **MSI Afterburner:** leitura direta da memória compartilhada `MAHMSharedMemory` para sensores de CPU e GPU quando ativo.
3. **Storage IOCTL Nativo:** `IOCTL_STORAGE_QUERY_PROPERTY` (`PropertyId` `52` e `51`) via `CreateFileW`/`DeviceIoControl` para temperatura de unidades NVMe/SATA.
4. **NVIDIA (`nvidia-smi`):** fallback para telemetria e temperatura de GPU NVIDIA quando disponível no `PATH` ou `System32`.

---

## Requisitos

- **Sistema Operacional:** Windows 10 ou Windows 11.
- **Build / Execução via código:** [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (testado com `net8.0-windows`).
- **Execução do binário *framework-dependent*:** .NET 8 Desktop Runtime (`WindowsDesktop.App`).
- **Integrações opcionais para sensores estendidos:**
  - [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) com *Options > Remote Web Server > Run* ativo na porta configurada (`8085` por padrão).
  - MSI Afterburner ativo em segundo plano.
  - Driver NVIDIA com `nvidia-smi.exe` acessível.

---

## Build, Execução e Publicação

```powershell
# Restaurar e compilar em Release
dotnet build PCMonitorWidget.sln -c Release

# Executar diretamente em Release
dotnet run --project PCMonitorWidget.csproj -c Release

# Publicar binário framework-dependent (requer .NET 8 Desktop Runtime no destino)
dotnet publish PCMonitorWidget.csproj -c Release -r win-x64 --self-contained false

# Publicar binário standalone (self-contained, sem exigir runtime pré-instalado)
dotnet publish PCMonitorWidget.csproj -c Release -r win-x64 --self-contained true
```

O executável compilado em `Release` é gerado em `bin\Release\net8.0-windows\PCMonitorWidget.exe`.

---

## Configuração

### Variáveis de Ambiente

| Variável | Padrão | Faixa Aceita | Descrição |
| :--- | :---: | :---: | :--- |
| `LHM_PORT` | `8085` | `1..65535` | Porta HTTP local do LibreHardwareMonitor (`127.0.0.1`) |
| `POLL_INTERVAL_MS` | `1000` | `250..60000` | Intervalo de atualização das métricas em milissegundos |

### Persistência Local e Autostart

- **`config.json`:** gravado em UTF-8 (sem BOM) no diretório do executável (`AppContext.BaseDirectory`), armazenando `x`, `y`, `width`, `height`, `is_pinned` e `start_with_windows`.
- **Inicialização com o Windows:** registrada em `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` sob o valor `PCMonitorWidget` apontando para o caminho do executável atual (`Environment.ProcessPath`).

---

## Estrutura do Projeto

```text
├── App.xaml / App.xaml.cs                  # Tema global, tratamento global de exceções e posicionamento multi-monitor
├── MainWindow.xaml / MainWindow.xaml.cs    # Janela principal frameless, loop PeriodicTimer e seções de telemetria
├── HardwareSpecsWindow.xaml(.cs)           # Janela secundária de especificações completas de hardware
├── Controls/
│   ├── CollapsibleSection.xaml(.cs)        # Seção colapsável com cabeçalho, badge, barra/sparkline e corpo
│   ├── DetailedTemperaturesControl.xaml(.cs) # Painel de sensores térmicos individuais e banner de orientação LHM
│   ├── ModernProgressBar.cs                # Barra de progresso customizada
│   ├── ProcessListControl.xaml(.cs)        # Lista Top 5 processos com menu de contexto para encerramento
│   ├── SparklineControl.cs                 # Gráfico histórico contínuo com escala e linhas de referência
│   ├── TemperatureGraphItem.cs             # Card térmico reutilizável com mín–máx e sparkline colorido
│   └── ThreadMiniBars.cs                   # Mini barras de carga por thread lógica
├── Interop/
│   └── NativeMethods.cs                    # Declarações Win32 P/Invoke (kernel32, ntdll, powrprof, pdh, iphlpapi, user32)
├── Models/
│   ├── AppConfig.cs                        # Modelo de persistência de config.json
│   ├── HardwareSpecsModels.cs              # Contratos e exportação em texto do inventário de hardware
│   └── MetricsModels.cs                    # Snapshots e DTOs de telemetria
├── Services/
│   ├── ConfigService.cs                    # Leitura/gravação de config.json e Registro HKCU\...\Run
│   ├── Formatters.cs                       # Formatação invariante de velocidades/tamanhos e paleta térmica
│   ├── HardwareSpecsCollector.cs           # Coleta assíncrona híbrida (CIM/Storage + Registro/Win32/nvidia-smi)
│   ├── MetricsCollector.cs                 # Engine assíncrona de telemetria, sensores térmicos e gerenciamento de processos
│   └── PdhProcessMonitor.cs                # Query PDH única thread-safe para GPU, Disco e clock efetivo
├── PCMonitorWidget.csproj                  # Configuração SDK-style (.NET 8.0-windows, WPF, Nullable)
└── PCMonitorWidget.sln                     # Solução Visual Studio / MSBuild
```

---

## Privacidade e Limitações Conhecidas

- **Operação 100% local:** nenhum dado de hardware, lista de processos ou identificador do sistema é transmitido para fora da máquina; o aplicativo consulta apenas `127.0.0.1` quando o LibreHardwareMonitor está habilitado.
- **Atividade de rede por processo:** exibida como estimativa baseada em conexões TCP `ESTABLISHED` / endpoints UDP e `IO_COUNTERS.OtherTransferCount`, pois contabilidade exata por pacote exige ETW/privilégios administrativos.
- **Processos protegidos e sensores restritos:** finalizar processos de sistema/elevados e ler determinados sensores de hardware sem LHM/Afterburner pode exigir execução como Administrador.
