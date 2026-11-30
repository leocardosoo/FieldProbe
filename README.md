# FieldProbe

**Português** · [English](README.en.md)

**Teste de comunicação com devices industriais, numa ferramenta só.**
Conecte, navegue, monitore, escreva e diagnostique CLPs, inversores, gateways, servidores OPC UA e brokers MQTT, com log do tráfego, tendência e gravação em CSV.

![FieldProbe](docs/images/pt/01-janela-principal.png)

📖 **[Manual de uso com imagens](#manual-de-uso)**

| Protocolo | Navegação | Leitura / escrita | Monitoramento | Diagnóstico |
|---|---|---|---|---|
| **Modbus TCP** | árvore sugerida | ✔ todos os tipos, 4 ordens de byte | polling | FC 43 (identificação), segurança |
| **Modbus RTU (serial)** | árvore sugerida | ✔ | polling | FC 43, erros de CRC/linha |
| **Modbus RTU over TCP** | árvore sugerida | ✔ | polling | FC 43 |
| **OPC UA** | ✔ browse real (sob demanda) | ✔ tipo nativo detectado | **subscription nativa** | política de segurança, login anônimo, ServerStatus, relógio |
| **MQTT 3.1.1** | ✔ tópicos descobertos | ✔ publish, campos JSON | **notificação nativa** | TLS, autenticação, tópicos/retained |
| **Siemens S7** (200/300/400/1200/1500) | DBs/M/I/Q sugeridos | ✔ bits, INT, REAL, STRING S7 | polling | PUT/GET, PDU |
| **EtherNet/IP** (ControlLogix, CompactLogix, Micro800, MicroLogix, SLC, PLC-5, Omron NJ/NX) | ✔ tags do controlador e de programa (Logix) | ✔ | polling | ListIdentity (produto, firmware, serial) |
| **Mitsubishi MC / SLMP** (Q, L, iQ-R, iQ-F/FX5) | D/M/X/Y/W/B/R/T/C/SM/SD sugeridos | ✔ bits, Int16/32, Real, String, bit de palavra | polling | modelo da CPU, RUN/STOP (SD203), último erro (SD0) |
| **Omron FINS** TCP/UDP (CS1, CJ1/CJ2, CP1L-E/CP1H, NJ/NX) | D/CIO/W/H/A/T/C/E sugeridos | ✔ bits, INT/DINT, REAL, String | polling | modelo e versão, RUN/MONITOR/PROGRAM, erros fatais e não fatais |

Também inclui:
- **Scanner de rede OT** (Ferramentas → Scanner): varre uma faixa de IPs, identifica Modbus (FC 43), EtherNet/IP (ListIdentity), Siemens S7 (COTP), OPC UA (HEL/ACK), MQTT (testa acesso anônimo), DNP3, IEC 104, Omron (handshake FINS/TCP + modelo da CPU), Mitsubishi (MC/SLMP nas portas 5000/5001, confirmado pelo modelo da CPU; GX Works na 5007) e serviços como Telnet, FTP, HTTP, SMB, RDP e VNC. Gera achados de segurança e cria conexões com um clique.
- **Relatório de auditoria de segurança OT** (Ferramentas → Relatório): junta a varredura e o diagnóstico das conexões num HTML com nota de exposição, recomendações priorizadas, inventário e boas práticas. Para PDF, use Ctrl+P → Salvar como PDF.
- **Edição de item** (duplo clique ou F2): nome amigável, tipo, ordem, ciclo, **escala, offset e unidade**. A escrita converte o valor de engenharia de volta para o valor bruto.
- **Alarmes por item**: limite alto/baixo (sobre o valor com escala) e falha de comunicação. A linha fica vermelha, há uma aba de histórico com reconhecimento, som opcional e contador na barra de status.
- **Tendência com várias séries**: marque "Gráfico" nos itens; cada série tem uma cor. Tem janela de tempo (1 min a 1 h), escalas independentes, pausa, linhas de alarme e exportação em PNG.
- **Detector de tipo (Modbus)**: lê os registradores e mostra todas as interpretações (UInt16, Int16, Int32, Float32, Float64, texto, em todas as ordens de byte), marcando as plausíveis.
- **Log de comunicação** com o tráfego bruto em hex e decodificado (MBAP/RTU, pacotes MQTT, ListIdentity) ou o trace de cada serviço (OPC UA, S7, CIP). Tem filtro e exportação.
- **Tela de teste (IHM)** (Ferramentas → Tela de teste, ou botão IHM): monte telas livres com lâmpadas, botões (alternar, pulso, ligar, desligar, valor fixo, ir para tela, voltar), mostradores com alarme, campos de setpoint, barras, textos e símbolos animados (motor, bomba, válvula, tanque, esteira, sinaleiro), ligados às variáveis de qualquer conexão. Também tem tubulação com fluxo animado, indicador de estados, medidor de ponteiro, mini tendência, painéis e imagens. Aceita imagem de fundo (tela sinóptica da máquina), visual claro ou industrial e modo tela cheia (F11) para TV/andon. Editor com desfazer/refazer, seleção múltipla, copiar/colar entre telas, zoom e travar. No modo Executar: faixa de alarmes, faceplate ao clicar, piscar em alarme e elementos que aparecem conforme um bit. No modo Executar, os valores atualizam ao vivo e os botões escrevem no equipamento (com confirmação opcional). As telas são salvas no projeto `.fpx`.
- **Decodificador de pacotes** (duplo clique numa linha TX/RX do log): explica o pacote campo por campo, com os bytes destacados. Cobre Modbus TCP/RTU (MBAP, funções, exceções, CRC), Siemens S7 (TPKT, COTP, S7comm: Setup, Read/Write Var, SZL), EtherNet/IP (encapsulamento, CPF, CIP, Unconnected Send, ListIdentity), MQTT 3.1.1, Mitsubishi MC 3E e Omron FINS (FINS/TCP, cabeçalho FINS, área de memória, estado da CPU e códigos de término).
- **Data Access View** com valor, qualidade, timestamp, latência, ciclo, contadores e último erro.
- **Gráfico de tendência** do item selecionado.
- **Gravação em CSV** de todas as leituras (Ctrl+R), com `;` para abrir direto no Excel em português.
- **Projetos `.fpx`**. As senhas são cifradas com o DPAPI do Windows.
- **Confirmação antes de escrever**, como proteção de processo.
- **Reconexão automática** em todos os protocolos.
- **Português e inglês** (Exibir → Idioma), com troca na hora; na primeira execução segue o idioma do Windows.
- **Tema escuro industrial** (padrão) ou claro de alto contraste (Exibir → Tema, Ctrl+Shift+T).
- Atalhos: Ctrl+N (nova conexão), F9/F10 (conectar/desconectar), F5 (atualizar), Ctrl+S, Ctrl+O, Del, Ctrl+Enter (escrever).

---

## Manual de uso

As imagens abaixo foram feitas com o projeto de exemplo `samples/demo-simuladores.fpx` e os 7 simuladores da pasta `tools/` rodando. Dá para reproduzir tudo sem nenhum equipamento.

### 1. Conhecendo a janela principal

![Janela principal](docs/images/pt/01-janela-principal.png)

| Área | O que é |
|---|---|
| **Projeto** (esquerda) | As conexões do projeto, com o estado de cada uma (Conectado, Reconectando, Falha) e a árvore de variáveis do equipamento. Duplo clique numa variável para monitorá-la. |
| **Endereço** (topo) | Para monitorar qualquer endereço digitado à mão: escolha o tipo, a ordem dos bytes (Modbus), o tamanho (strings) e o ciclo, e clique em **Monitorar**. A linha de ajuda embaixo mostra os formatos aceitos pelo protocolo da conexão selecionada. |
| **Data Access View** | As variáveis monitoradas: valor com unidade, qualidade (Good/Uncertain/Bad), alarme, timestamp e último erro. Botão direito no cabeçalho escolhe as colunas (latência, leituras, erros, tipo, escala...). |
| **Tendência / Alarmes / Escrita** | Gráfico do item selecionado, histórico de alarmes e escrita de valores. |
| **Log de comunicação** | Todo o tráfego (TX/RX em hex e decodificado), mudanças de estado e erros. Tem filtro, "Só erros e avisos" e exportação. |
| **Barra de status** | Alarmes ativos, gravação em andamento e quantas conexões estão ativas. |

**Para começar rápido:** suba os simuladores (`python tools/modbus_sim.py`, etc.), abra `samples/demo-simuladores.fpx` em **Arquivo → Abrir projeto** e clique em **Conectar todas**.

### 2. Criando uma conexão

![Nova conexão](docs/images/pt/02-nova-conexao.png)

1. Clique em **Nova conexão** (Ctrl+N).
2. Escolha o **Protocolo**. O formulário muda conforme o protocolo: IP e porta, porta COM (Modbus RTU), URL do endpoint (OPC UA), rack/slot (S7), Path (EtherNet/IP), série da CPU (Mitsubishi), transporte e nós (Omron).
3. Use **Testar rede (ping + porta)** para conferir se o equipamento responde antes de salvar. O teste diz se a porta está aberta, fechada (o equipamento respondeu, mas nada escuta nela) ou sem resposta (firewall, rota ou IP errado).
4. Clique em **Salvar** e depois em **Conectar** (F9).

### 3. Adicionando variáveis

Há três jeitos:

- **Pela árvore:** expanda a conexão e dê duplo clique numa variável. No OPC UA, no MQTT e no EtherNet/IP (ControlLogix/CompactLogix) a árvore vem do próprio equipamento.
- **Pelo campo Endereço:** digite o endereço (ex.: `HR:100`, `DB1.DBD4`, `D100`, `ns=2;s=Linha1.Temperatura`), escolha o tipo e clique em **Monitorar**.
- **Pelo botão "+" numa pasta da árvore:** cria uma variável com nome, tipo e ordem dos bytes, que fica salva no projeto (útil em CLPs que não informam os nomes das variáveis, como S7, Modbus, Mitsubishi e Omron).

Não sabe quais DBs ou registradores existem? Use **Conexão → Procurar endereços**. A busca lê em lote, não escreve nada, e a árvore passa a mostrar só o que existe:

![Procurar endereços](docs/images/pt/11-procurar-enderecos.png)

### 4. Escala, unidade e alarmes de um item

![Editar item](docs/images/pt/04-editar-item.png)

Dê duplo clique numa linha da Data Access View (ou F2):

- **Identificação:** nome amigável (ex.: "Nível do tanque" no lugar de `IR:1`).
- **Leitura:** tipo, ordem dos bytes, tamanho e ciclo. O botão **Detectar tipo** ajuda quando o valor vem estranho.
- **Escala e unidade:** valor exibido = valor bruto × escala + offset. Ex.: registrador 724 com escala 0,1 → 72,4 °C. Na escrita, o valor digitado é convertido de volta para o bruto.
- **Alarmes:** limite alto e baixo (sobre o valor com escala) e alarme de falha de comunicação ou de equipamento em falha (ex.: CPU em STOP).

### 5. Tendência e alarmes

![Alarmes](docs/images/pt/05-alarmes.png)

- A aba **Tendência** mostra o gráfico do item selecionado, com janela de tempo, pausa e as linhas dos limites de alarme.
- Um item em alarme fica vermelho na Data Access View, e a barra de status mostra quantos alarmes estão ativos.
- A aba **Alarmes** guarda o histórico: eventos novos ficam em vermelho até serem reconhecidos (**Reconhecer todos**), e o retorno ao normal aparece em verde.

### 6. Escrevendo valores

![Escrita](docs/images/pt/06-escrita.png)

Selecione o item, abra a aba **Escrita**, digite o novo valor e clique em **Escrever** (Ctrl+Enter). Com **Confirmar antes de escrever** ligado (padrão), o FieldProbe mostra o valor, o endereço e a conexão antes de enviar. Bool aceita 1/0, true/false, on/off e sim/não; números aceitam vírgula ou ponto.

### 7. Log de comunicação e decodificador de pacotes

![Decodificador de pacotes](docs/images/pt/07-decodificador.png)

Dê duplo clique numa linha TX ou RX do log. O decodificador explica o pacote campo por campo: clique num campo para destacar os bytes dele, ou num byte para achar o campo. Funciona com Modbus TCP/RTU, Siemens S7, EtherNet/IP, MQTT, Mitsubishi MC 3E e Omron FINS. **Copiar explicação** gera um texto pronto para mandar ao suporte do fabricante.

### 8. Diagnóstico do equipamento

![Diagnóstico](docs/images/pt/08-diagnostico.png)

Selecione uma conexão aberta e clique em **Diagnóstico**. O resultado depende do protocolo: identificação (modelo, firmware, número de série), estado da CPU (RUN/STOP), buffer de diagnóstico do S7, último erro, política de segurança do OPC UA, sessão, estatísticas de comunicação e alertas de segurança. **Copiar relatório** leva tudo para a área de transferência.

### 9. Detector de tipo (Modbus)

![Detectar tipo](docs/images/pt/10-detectar-tipo.png)

Com uma conexão Modbus aberta, digite o registrador no campo **Endereço** (ex.: `IR:1`) e clique em **Detectar tipo**. O FieldProbe lê os registradores e mostra todas as interpretações possíveis (UInt16, Int16, Int32, Float32, Float64, texto, em todas as ordens de byte), marcando com ✔ as que dão um valor plausível. Compare com o valor esperado (painel da máquina, IHM, manual) e clique em **Usar selecionado**.

### 10. Scanner de rede OT e relatório de auditoria

![Scanner de rede OT](docs/images/pt/09-scanner.png)

Em **Scanner**, informe a faixa de IPs (ex.: `192.168.1.0/24`, `192.168.1.10-50`) e clique em **Iniciar varredura**. Para cada equipamento encontrado aparecem os protocolos, a identificação (modelo e firmware lidos do próprio equipamento) e os achados de segurança, com recomendações. **Criar conexão** adiciona o equipamento ao projeto já com o protocolo certo.

> Use somente em redes que você tem autorização para analisar. Em produção, prefira paralelismo baixo.

Depois, **Auditoria** gera um relatório HTML com nota de exposição, recomendações priorizadas, inventário de ativos, o diagnóstico das conexões e boas práticas. Para PDF, abra no navegador e use Ctrl+P → Salvar como PDF.

### 11. Tela de teste (IHM)

![Editor da IHM](docs/images/pt/12-ihm-editor.png)

Clique em **IHM** para montar telas ligadas às variáveis de qualquer conexão:

1. Clique num elemento da caixa à esquerda (lâmpada, botão, mostrador, setpoint, barra, motor, bomba, válvula, tanque, esteira, sinaleiro, tubulação, estados, medidor, tendência, painel, imagem) para adicioná-lo.
2. Arraste para posicionar; o canto azul muda o tamanho. Ctrl+Z desfaz, Ctrl+C/V copia entre telas, Ctrl+D duplica.
3. No painel da direita, escolha a **Conexão** e o **Endereço** (ou ligue a um item da Data Access View, que já traz escala, unidade e alarme), as cores, o formato e os limites.
4. Em **Visual**, escolha Claro, Industrial ou Alto desempenho (ISA-101). Dá para usar uma imagem de fundo (a tela sinóptica da máquina).

Clique em **Executar** para operar:

![IHM executando](docs/images/pt/13-ihm-executando.png)

No modo Executar os valores atualizam ao vivo, os símbolos se animam, os alarmes piscam, a faixa de alarmes mostra o que está ativo e os botões escrevem no equipamento (com confirmação, se **Confirmar escritas** estiver marcado). Clicar num elemento com faceplate abre os detalhes da variável. **Tela cheia** (F11) serve para TV ou andon. As telas são salvas junto com o projeto `.fpx`.

### 12. Gravação, projetos e exportação

- **Gravar CSV** (Ctrl+R) grava cada leitura dos itens monitorados até você clicar em **Parar gravação**. O arquivo usa `;` e abre direto no Excel em português.
- **Monitoramento → Exportar valores atuais** salva uma linha por item, com valor, qualidade e alarme.
- **Arquivo → Salvar projeto** (Ctrl+S) guarda conexões, itens, escalas, alarmes e telas da IHM num arquivo `.fpx`. Senhas ficam cifradas com o DPAPI do Windows. O `.fpx` pode ser aberto com duplo clique (associação feita pelo instalador).

### 13. Tema e idioma

![Tema claro](docs/images/pt/14-tema-claro.png)

- **Exibir → Tema escuro** (ou Ctrl+Shift+T, ou o botão ☼) alterna entre o tema escuro industrial e o claro de alto contraste, que é melhor ao sol.
- **Exibir → Idioma** troca entre português e inglês na hora, inclusive as mensagens dos drivers. Na primeira execução, o FieldProbe segue o idioma do Windows (ou o escolhido no instalador).

### 14. Atalhos

| Atalho | Ação |
|---|---|
| Ctrl+N | Nova conexão |
| F9 / F10 | Conectar / Desconectar |
| F5 | Atualizar a árvore |
| F2 | Editar o item selecionado |
| Del | Remover o item selecionado |
| Ctrl+Enter | Escrever o valor |
| Ctrl+R | Gravar CSV / parar gravação |
| Ctrl+S / Ctrl+O | Salvar / abrir projeto |
| Ctrl+Shift+T | Alternar tema escuro/claro |
| F11 (na IHM) | Tela cheia |

---

## Como compilar e rodar

**Requisitos:** Windows 10/11 e Visual Studio 2022 17.8+ (carga ".NET desktop development"), ou o .NET 8 SDK.

1. Abra `FieldProbe.sln` e pressione **F5**. O Visual Studio restaura os pacotes NuGet automaticamente.
   Pela linha de comando: `dotnet run --project src/FieldProbe.App`
2. Para testar sem hardware, suba um dos simuladores da pasta `tools/` e crie a conexão correspondente.
3. Testes automatizados: `dotnet test` na raiz do repositório.

## Simuladores (pasta `tools/`)

| Simulador | Comando | Conexão no FieldProbe |
|---|---|---|
| Modbus TCP | `python tools/modbus_sim.py` (sem dependências) | Modbus TCP · 127.0.0.1:502 |
| MQTT (broker + devices) | `python tools/mqtt_sim.py` (sem dependências) | MQTT · 127.0.0.1:1883 |
| OPC UA | `pip install asyncua` e depois `python tools/opcua_sim.py` | OPC UA · `opc.tcp://127.0.0.1:4840/fieldprobe/` |
| Siemens S7 (CPU 1214C) | `python tools/s7_sim.py` (sem dependências) | Siemens S7 · 127.0.0.1:102 · rack 0 / slot 1 |
| Siemens S7 · linha de montagem (DB1 a DB20, ~200 variáveis) | `python tools/s7_linha_sim.py` (precisa do `s7_sim.py` na mesma pasta) | Siemens S7 · 127.0.0.1:102 · rack 0 / slot 1 |
| EtherNet/IP (CompactLogix) | `python tools/eip_sim.py` (sem dependências) | EtherNet/IP · 127.0.0.1 · ControlLogix · Path 1,0 |
| Mitsubishi (MC 3E binário) | `python tools/mc_sim.py` (sem dependências; `--serie iqf` para X/Y octais) | Mitsubishi MC (SLMP) · 127.0.0.1:5000 |
| Omron (FINS TCP e UDP) | `python tools/fins_sim.py` (sem dependências) | Omron FINS · 127.0.0.1:9600 · TCP ou UDP |
| Projeto pronto | abra `samples/demo-simuladores.fpx` e clique em **Conectar todas** | os 7 simuladores, uma variável em cada (suba os simuladores que for usar) |
| CLI rápida | `python tools/fieldprobe_cli.py modbus 127.0.0.1 r HR:0` | (terminal) |

Os simuladores escrevem as mensagens em português quando o Windows está em português, e em inglês nos outros casos; para forçar, use `FIELDPROBE_LANG=pt` ou `FIELDPROBE_LANG=en`.

Para Siemens S7 sem CLP, use o PLCSIM Advanced ou um S7-1200 de bancada. Para EtherNet/IP, use um CompactLogix ou o Studio 5000 Logix Emulate.

O `modbus_sim.py` simula falhas: `--delay 300` (latência), `--drop 20` (20% de timeouts) e `--unit 5` (testa Unit ID errado).
Com `--mapa-real`, o `modbus_sim.py` só tem algumas faixas (HR:0-19, HR:100-149, IR:0-9, CO:0-15, DI:0-7), como um equipamento real: bom para testar o **Procurar endereços**.
O `mqtt_sim.py` aceita `--user/--password` para testar a autenticação.
O `s7_sim.py` aceita os comandos `stop`, `run` e `erro` no terminal (modo da CPU e buffer de diagnóstico).
Para testar o **Procurar DBs**: `python tools/s7_sim.py --dbs 1,10,100,999 --otimizado 10` (DB10 existe mas é otimizado).
O `mc_sim.py` simula uma máquina (contador em D0, temperatura Float32 em D10, motor M0/Y0) e aceita `stop`, `run` e `erro` no terminal.
O `fins_sim.py` simula uma CJ2M (contador em D0, temperatura REAL em D10, motor em W0.00/100.00) e aceita `program`, `monitor`, `run` e `erro` no terminal.
O `eip_sim.py` devolve erros CIP reais para testar a tradução: tag `Inexistente`, `Valores[50]` ou Path errado.

### Mitsubishi: configurar a CPU

O MC Protocol precisa de uma porta aberta na CPU. No GX Works, nas configurações Ethernet da CPU (ou do módulo Ethernet), adicione uma conexão **MC Protocol** (no iQ-F: **SLMP**), protocolo **TCP**, com uma porta livre (ex.: 5000), e deixe o código de comunicação em **Binário**. Para escrever com a CPU em RUN, habilite a escrita em RUN na mesma tela. Grave os parâmetros e reinicie a CPU. Na conexão do FieldProbe, use o mesmo IP e porta e escolha a série (Q/L, iQ-R ou iQ-F).

### Omron: configurar a CPU

O FINS já vem habilitado na porta Ethernet das CPUs Omron (porta 9600). Para FINS/TCP, confira na configuração da porta Ethernet (CX-Programmer → Unit Setup) se o FINS/TCP está habilitado e se não há proteção por IP bloqueando o PC. Alguns CP1L-E/CP1H só aceitam FINS/UDP: nesse caso, escolha o transporte UDP na conexão (o nó do CLP é, por padrão, o último número do IP dele). Em NJ/NX, use variáveis com endereço AT na memória (ex.: D) para ler pelo FINS.

## Formatos de endereço

| Protocolo | Exemplos |
|---|---|
| Modbus | `HR:0`, `IR:10`, `CO:3`, `DI:7` (0-based) ou `40001`, `30011` (1-based). Para Float32 escolha o tipo, e se o valor vier estranho troque a ordem (ABCD/CDAB...). |
| OPC UA | `ns=2;s=Linha1.Temperatura`, `ns=3;i=1001` (ou navegue e dê duplo clique) |
| MQTT | `fabrica/linha1/temperatura`, campo JSON `fabrica/linha2/dados\|motor.rpm`, monitoramento com curinga `fabrica/+/status` |
| Siemens S7 | `DB1.DBW0` (INT), `DB1.DBD4` (REAL), `DB1.DBX0.0`, `MW10`, `M0.1`, `I0.0`, `QW2` |
| EtherNet/IP | `MeuTag`, `Program:MainProgram.Contador`, `Array[3]`, `UDT.Membro`; SLC/MicroLogix: `N7:0`, `F8:1` |
| Omron | `D100` (INT), `D200` + Float32 (usa D200 e D201), `D100.05` (bit), `0.00` / `100.00` (CIO), `CIO100`, `W10.03`, `H5`, `A100`, `T0`, `C0`, `E0_100` |
| Mitsubishi | `D100` (Int16), `D200` + Float32 (usa D200 e D201), `M10`, `X1F`, `Y20`, `W1A`, `R0`, `TN0`, `CN0`, `SM400`, `SD203`, `D100.5` (bit de palavra). X/Y/W/B em hexadecimal; no iQ-F, X/Y em octal. |

**Tipo `Auto`:** no OPC UA usa o tipo nativo do nó; no MQTT detecta número, booleano ou texto; no S7 deduz pelo tamanho (X→Bool, B→Byte, W→INT, D→REAL); no EtherNet/IP deduz pelo tamanho do tag; no Mitsubishi e no Omron usa Bool para bits e Int16 para palavras.

## Arquitetura

```
FieldProbe.sln
├── src/FieldProbe.Core                 contratos e lógica comum (sem UI)
│   ├── IProtocolDriver / DriverBase    leitura, escrita, browse, subscription, reconexão, estatísticas
│   ├── DriverInfo / DriverRegistry     metadados do protocolo → formulário de conexão gerado automaticamente
│   └── Codec/ValueCodec                conversão de tipos, big-endian, registradores e ordem de bytes
├── src/FieldProbe.Drivers.Modbus       TCP, RTU serial, RTU over TCP (implementação própria) + FC 43
├── src/FieldProbe.Drivers.OpcUa        Workstation.UaClient (MIT): browse, subscriptions, diagnóstico de segurança
├── src/FieldProbe.Drivers.Mqtt         MQTT 3.1.1 próprio (TLS, QoS 0/1, descoberta de tópicos, JSON)
├── src/FieldProbe.Drivers.Siemens      S7netplus (MIT)
├── src/FieldProbe.Drivers.EtherNetIP   libplctag (MPL-2.0) + ListIdentity próprio + listagem de tags Logix
├── src/FieldProbe.Drivers.Mitsubishi   MC Protocol / SLMP frame 3E binário (implementação própria)
├── src/FieldProbe.Drivers.Omron        FINS sobre TCP e UDP (implementação própria)
├── src/FieldProbe.App                  WPF (MVVM sem frameworks), tema próprio, tendência, gravação CSV
├── tests/FieldProbe.Tests              testes xUnit (codec, endereços, idiomas, consistência das traduções)
├── samples/                            projeto de exemplo com os 7 simuladores
├── tools/                              simuladores Modbus/MQTT/OPC UA/S7/EtherNet/IP/Mitsubishi/Omron e CLI em Python
├── build/                              publish.ps1 (self-contained) e installer.iss (Inno Setup)
```

### Adicionar um protocolo

1. Crie `src/FieldProbe.Drivers.Xxx` (net8.0) com referência ao `FieldProbe.Core`.
2. Herde de `DriverBase` e implemente `OpenAsync`, `CloseAsync`, `BrowseAsync`, `ReadCoreAsync` e `WriteCoreAsync`. Se o protocolo tiver notificação nativa, sobrescreva também `Subscribe`. Para ter diagnóstico, implemente `IDiagnosticsProvider`.
3. Exponha um `DriverInfo` com as opções (`DriverOption`). O diálogo de conexão é gerado a partir delas.
4. Registre em `App.xaml.cs → RegisterDrivers()` e adicione a referência no `FieldProbe.App.csproj`.
5. Textos visíveis ao usuário vão em `Strings.resx` (português) e `Strings.en.resx` (inglês) do projeto do driver, lidos com `R.T("Chave")` / `R.F("Chave", args)` (copie o `R.cs` de outro driver). O `dotnet test` confere se os dois arquivos têm as mesmas chaves e os mesmos `{0}`.

## Distribuição

```powershell
.\build\publish.ps1 -Version 1.0.0          # gera artifacts\publish (não exige .NET na máquina do cliente)
iscc build\installer.iss /DAppVersion=1.0.0 # gera artifacts\installer\FieldProbe-Setup-1.0.0.exe
```

O instalador oferece português e inglês; o idioma escolhido nele vira o idioma inicial do app.
