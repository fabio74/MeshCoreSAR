# MeshCore Tracker MAUI 1.19.7 GPS5 – Diagnostica telemetria

Prima conversione dell'MVP Python v2.1 in C# / .NET MAUI per Visual Studio.

## Funzioni incluse

- Windows + macOS (Mac Catalyst) nello stesso progetto MAUI.
- USB seriale a 115200 baud tramite `System.IO.Ports`.
- framing USB MeshCore `<` / `>` con lunghezza uint16 little-endian.
- `CMD_APP_START`, `CMD_DEVICE_QUERY`, sincronizzazione ora e `CMD_GET_CONTACTS`.
- elenco contatti con checkbox.
- polling sequenziale dei contatti selezionati.
- rispetto del `suggested_timeout` di `RESP_CODE_SENT (0x06)`.
- un retry in caso di errore/timeout.
- decodifica `0x8B` + Cayenne LPP GPS `0x88` e sensori già gestiti dalla versione Python.
- CSV separato per contatto.
- GPX 1.1 con una traccia per dispositivo.
- mappa Leaflet con OpenStreetMap, OpenTopoMap, Esri Satellite.
- visibilità indipendente di ogni traccia.
- coordinate più recenti di tutti i dispositivi nella barra bassa.
- GeoTIFF offline con zoom/pan tramite Leaflet.
- script inclusi per incorporare localmente Leaflet, Proj4js e geotiff.js prima della build destinata all'uso offline.

## GeoTIFF MVP

Il loader offline legge il raster direttamente nel WebView tramite geotiff.js e supporta inizialmente:

- EPSG:4326
- EPSG:3857
- WGS84 / UTM nord EPSG:32601..32660
- WGS84 / UTM sud EPSG:32701..32760

I raster grandi vengono ridimensionati a massimo 2500 px sul lato maggiore per la visualizzazione. Le tracce originali non vengono modificate.

## Requisiti Windows

- Windows 10 1809+ / Windows 11
- Visual Studio 2022 con workload **.NET Multi-platform App UI development**
- .NET 10 SDK / MAUI workload

Aprire `MeshCoreTracker.sln`, scegliere target **Windows Machine** e avviare.

Da terminale, dopo aver installato il workload MAUI:

```powershell
dotnet workload install maui
dotnet restore MeshCoreTracker\MeshCoreTracker.csproj
dotnet build MeshCoreTracker\MeshCoreTracker.csproj -f net10.0-windows10.0.19041.0
```

### Preparare la build per mappe offline

Quando si dispone di Internet, eseguire una sola volta:

```powershell
powershell -ExecutionPolicy Bypass -File .\PREPARA_MAPPA_OFFLINE_WINDOWS.ps1
```

Lo script scarica le librerie JavaScript nel progetto e sostituisce `map.html` con la variante completamente locale. Dopo la compilazione, queste librerie vengono incorporate nell'app e non devono più essere scaricate sul portatile operativo. Su macOS usare `./PREPARA_MAPPA_OFFLINE_MACOS.sh`.

## macOS

La build Mac Catalyst deve essere eseguita su un Mac compatibile con Xcode. Il livello seriale è isolato in `Services/SerialTransport.cs`; se Mac Catalyst limita l'accesso diretto alla seriale USB in uno scenario di distribuzione/sandbox, potrà essere sostituito con un adapter nativo senza modificare protocollo, polling, mappe, CSV o GPX.

## Dati registrati

CSV:

`FileSystem.AppDataDirectory/data/YYYY-MM-DD/YYYY-MM-DD_HH-mm-ss_Contatto.csv`

GPX:

`FileSystem.AppDataDirectory/exports/MeshCoreTracks_YYYY-MM-DD_HH-mm-ss.gpx`

Il pulsante GPX apre inoltre il pannello di condivisione/esportazione del sistema.

## Test iniziale consigliato

1. Collegare il WIO L1 PRO Companion USB.
2. Avviare l'app Windows.
3. `Aggiorna` -> scegliere COM -> `Connetti`.
4. Verificare che compaiano tutti i contatti, inclusi GaucsFig1/2/3.
5. Selezionare GaucsFig1/2/3 per il polling.
6. IntPing = 15 s.
7. `Avvia`.
8. Verificare che la barra stato mostri Fig1 -> Fig2 -> Fig3 in sequenza e che tutte le coordinate vengano aggiornate.

Questa versione è pensata come baseline MAUI da confrontare con la Python v2.1, già verificata sul dispositivo reale.

## Correzione build 1.1

La versione 1.1 seleziona il target in base al sistema operativo di sviluppo:

- Windows: `net10.0-windows10.0.19041.0`
- macOS: `net10.0-maccatalyst`

Questo evita che un PC Windows debba ripristinare il workload Mac Catalyst solo per compilare la versione Windows.

Su Windows il workload .NET MAUI resta obbligatorio. Usare `VERIFICA_AMBIENTE_WINDOWS.ps1` per controllare SDK e workload installati.


## Correzione 1.2

Il modello `Contact` è stato rinominato in `MeshContact` per evitare il conflitto con `Microsoft.Maui.ApplicationModel.Communication.Contact`.


## 1.3
- Corretto il contrasto della barra laterale su Windows/MAUI con stili espliciti per pulsanti, picker, entry, label e checkbox.
- I pulsanti disabilitati restano visibili con contrasto sufficiente.


## 1.4
- Aggiunto supporto GeoTIFF EPSG:23032 (ED50 / UTM zona 32N) e EPSG:23033.
- Il messaggio di caricamento mostra ora il CRS proiettato rilevato e, se disponibile, il CRS geografico di base.
- Conversione ED50 -> WGS84 tramite Proj4 con trasformazione a 3 parametri per uso cartografico operativo. Per lavori geodetici ad alta precisione è preferibile una trasformazione ufficiale/griglia specifica dell'area.


## 1.5 — EXE singolo Windows
- Aggiunto `PUBBLICA_EXE_SINGOLO_WINDOWS.bat/.ps1`.
- Pubblicazione Windows x64 unpackaged, self-contained e `PublishSingleFile`.
- Output finale: `DIST_EXE\MeshCoreTracker.exe`.


## Versione 1.6 - distribuzione Windows affidabile

L'EXE MAUI/WinUI unpackaged puo' richiedere il Microsoft Visual C++ Redistributable.
Per questo la distribuzione consigliata e' ora un singolo installer EXE.

Procedura:
1. Con Internet disponibile, eseguire `SCARICA_VC_REDIST_WINDOWS.ps1` una volta.
2. Installare Inno Setup 6 sul PC di sviluppo.
3. Eseguire `CREA_SETUP_EXE_WINDOWS.bat`.
4. Distribuire solamente `DIST_SETUP\MeshCoreTracker_Setup.exe`.

Per diagnosi:
- `PUBBLICA_CARTELLA_WINDOWS.bat` crea `DIST_APP` senza single-file.
- Se `DIST_APP\MeshCoreTracker.exe` parte ma il vecchio EXE singolo no, il problema e' il bundling single-file.
- `DIAGNOSTICA_SXS.bat` crea `MeshCoreTracker_SxS.txt` con `sxstrace.exe`.


## 1.6.1
- Aggiunto `SCARICA_VC_REDIST_WINDOWS.bat`, che usa `curl.exe` e non è soggetto alla PowerShell Execution Policy.
- In alternativa gli script `.ps1` possono essere avviati con `powershell.exe -NoProfile -ExecutionPolicy Bypass -File ...`.


## 1.6.2
- Sidebar: barra di scorrimento verticale sempre visibile su Windows.
- La rotella del mouse continua a funzionare e la scrollbar può essere trascinata direttamente.
- Padding destro aumentato per lasciare spazio alla scrollbar.


## 1.6.3 — shutdown seriale Windows 10
- Sostituita la lettura `SerialPort.BaseStream.ReadAsync` con un reader dedicato basato su `SerialPort.Read` e `ReadTimeout=200 ms`.
- Alla chiusura: blocco nuove operazioni -> cancellazione polling -> arresto reader -> attesa eventuale write -> `SerialPort.Close/Dispose`.
- `Window.Destroying` richiama esplicitamente lo shutdown prima della distruzione della finestra.
- Eliminata la race tra lettura seriale pendente e chiusura della porta.
- Aggiunto reset del parser USB tra una connessione e la successiva.

### Test consigliato su Windows 10
1. Avvia l'app e connetti MeshCore.
2. Avvia polling e attendi qualche posizione.
3. Premi Stop, poi Disconnetti, attendi 2 secondi, quindi chiudi: questo è il test più conservativo.
4. Se stabile, ripeti chiudendo direttamente con X mentre polling/USB sono attivi: la v1.6.3 deve eseguire automaticamente la stessa sequenza di shutdown.

Se compare ancora una BSOD, annotare lo STOP CODE e il nome eventuale del file `.sys`; a quel punto il crash è da attribuire al livello driver/hardware e va analizzato il dump Windows.


## Versione 1.7

- Posizione del nodo MeshCore collegato via USB aggiornata automaticamente ogni 60 secondi.
- La posizione del nodo USB viene letta da `RESP_CODE_SELF_INFO (0x05)`, che contiene `adv_lat` e `adv_lon`, e mostrata sulla mappa con un triangolo blu.
- Il nodo USB compare anche nella barra inferiore delle coordinate.
- Aggiunto il logo fornito nella parte alta della sidebar, su riquadro bianco.
- Refresh COM rinforzato per Windows 10: nuova interrogazione ripetuta, reset dell'ItemsSource del Picker e fallback al registro `HARDWARE\DEVICEMAP\SERIALCOMM`.
- Il polling remoto e la richiesta della posizione locale condividono un gate di protocollo per evitare comandi concorrenti.


## Versione 1.8 — interfaccia barra laterale

- Barra di scorrimento verticale della sidebar sempre visibile; su Windows viene portata a circa 16 px per facilitarne il trascinamento.
- Sezioni `MESHCORE USB`, `CONTATTI DA INTERROGARE`, `POLLING / REGISTRAZIONE`, `TRACCE VISIBILI` e `MAPPA` comprimibili/espandibili.
- `MAPPA` parte chiusa per lasciare più spazio all'elenco delle tracce visibili.
- Logo ridotto a meno della metà dell'altezza precedente e mantenuto fisso in alto; durante lo scroll diventa ancora più compatto senza sparire.
- Pulsante `◀ / ▶` per comprimere l'intera barra laterale da 360 px a 54 px e lasciare più superficie alla mappa.
- Al cambio larghezza viene richiesto a Leaflet di ricalcolare la dimensione della mappa.


## Versione 1.9 — esportazione GPX con “Salva con nome”

Su Windows il pulsante **Esporta tracce GPX** apre ora il selettore file nativo di Windows.
L'utente sceglie direttamente cartella e nome del file; non viene più usata come destinazione finale la cartella interna `AppData\Local\...\Data\exports`.

Nome proposto: `MeshCoreTracks_YYYY-MM-DD_HH-mm-ss.gpx`.

Se l'utente preme **Annulla**, nessun file viene creato. Dopo il salvataggio l'app mostra il percorso effettivo scelto.


## Versione 1.10 — Import GPX
- Importazione di massimo 3 file GPX contemporaneamente.
- Supporto a tracce `trk/trkseg/trkpt`, rotte `rte/rtept` e waypoint come fallback.
- Tutte le tracce GPX importate sono visualizzate in rosso.
- Ogni GPX dispone di checkbox indipendente per mostra/nascondi e pulsante × per la rimozione.
- Le tracce GPX importate sono incluse nel comando **Adatta tracce** ma restano separate dalle tracce MeshCore registrate e non vengono riesportate automaticamente nel GPX della sessione.


## Versione 1.11

Correzioni UI rispetto alla 1.10:

- ripristinato e reso esplicito il logo `logo907x245.png` nell'header fisso della sidebar;
- il logo resta visibile durante lo scroll e si riduce senza scomparire;
- sostituiti i pulsanti delle sezioni comprimibili con header `Border` + `TapGestureRecognizer`;
- apertura/chiusura delle sezioni protetta da gestione eccezioni;
- eliminata la riconfigurazione della scrollbar tramite `HandlerChanged`;
- la scrollbar Windows viene cercata e allargata una sola volta dopo `Loaded`;
- il collasso/espansione dell'intera sidebar non modifica più dinamicamente le ColumnDefinitions interne;
- mantenute importazione fino a 3 GPX, export GPX con Salva con nome, polling MeshCore e GeoTIFF.

## Versione 1.12

Correzione logo:
- il PNG del logo viene ora incluso esplicitamente come `MauiImage` nel file `.csproj`;
- rinominato internamente in `meshcore_logo.png` per evitare problemi di risoluzione risorse;
- il logo resta nell'header fisso della sidebar, su sfondo bianco;
- aggiunte dimensioni minime esplicite per evitare layout a dimensione zero.

Dopo l'aggiornamento eliminare `bin` e `obj` prima della ricompilazione, perché le risorse MAUI vengono elaborate durante la build.


## Versione 1.13 — stabilità con GPX + tracce live

Correzioni mirate al caso con 2-3 GPX caricati e più dispositivi seguiti:

- le nuove posizioni live non reinviano più l'intera traccia al WebView; viene inviato solo il nuovo punto;
- il WebView mantiene al massimo circa 12.000 punti visuali per ciascuna traccia live, mentre il C# conserva comunque tutti i punti per CSV e GPX esportato;
- ciascun GPX importato usa al massimo 12.000 punti per la sola visualizzazione; se il file è più grande viene campionato mantenendo estremi e forma complessiva;
- nell'elenco GPX viene mostrato il numero di punti visualizzati rispetto agli originali;
- le chiamate JavaScript al WebView sono serializzate con un `SemaphoreSlim`, evitando EvaluateJavaScriptAsync concorrenti;
- Leaflet usa il renderer Canvas (`preferCanvas`) per ridurre il carico con più polilinee;
- un errore di rendering mappa non impedisce più il salvataggio CSV della telemetria.

Queste ottimizzazioni riguardano solo la visualizzazione. I dati live completi rimangono disponibili nei file CSV e nell'esportazione GPX della sessione.


## Versione 1.14 — chiusura seriale bloccante

La normale X di Windows / Alt+F4 viene intercettata tramite `AppWindow.Closing`.
Finché il nodo USB è connesso:
1. la richiesta di chiusura della finestra viene annullata temporaneamente;
2. compare un popup modale con spinner che chiede di attendere;
3. vengono cancellati polling contatti e richiesta posizione del nodo USB;
4. l'app attende la conclusione dei task in corso;
5. la seriale arresta il reader, attende eventuali scritture e chiude/dispose la COM;
6. solo quando la porta risulta chiusa viene distrutta la finestra.

Se la seriale non si chiude correttamente l'applicazione resta aperta e mostra un errore, invece di terminare lasciando la COM attiva.

`SerialTransport.DisconnectAsync()` è ora serializzato tramite un gate: se l'utente preme prima
"Disconnetti" e poi X, la chiusura attende la disconnessione già in corso invece di proseguire subito.


## Versione 1.14.1

Correzione compilazione Windows:
- `MauiWinUIWindow` viene referenziato come `Microsoft.Maui.MauiWinUIWindow`.
- Nessuna modifica alla logica di chiusura protetta della porta seriale introdotta nella 1.14.


## Versione 1.15 — messaggi MeshCore

Aggiunta una barra laterale destra richiudibile dedicata ai messaggi diretti (DM).

Funzioni:
- selezione di un contatto MeshCore oppure vista "Tutti i messaggi";
- ricezione dei messaggi contatto standard (0x07) e V3 (0x10);
- gestione notifica messaggi in attesa (0x83);
- svuotamento coda con CMD_SYNC_NEXT_MESSAGE (0x0A);
- invio DM tramite CMD_SEND_TXT_MSG (0x02);
- limite 160 byte UTF-8 visualizzato durante la scrittura;
- messaggi in ingresso/uscita mostrati come conversazione;
- SNR mostrato quando disponibile nel formato V3;
- barra messaggi destra comprimibile per restituire spazio alla mappa;
- messaggistica serializzata con lo stesso `_protocolCommandGate` usato da telemetria e posizione USB;
- la chiusura sicura della seriale della v1.14.1 include anche eventuali operazioni di sincronizzazione messaggi in corso.

La cronologia messaggi della v1.15 è mantenuta in memoria per la sessione corrente (massimo 1000 messaggi);
non viene ancora salvata su disco.


## Versione 1.15.1 — correzione pannello messaggi Windows

- sostituito il contenitore esterno `Border` della sidebar messaggi con un `Grid`;
- eliminato il rendering grigio dello stroke che su Windows copriva il contenuto;
- aggiunto separatore verticale dedicato;
- menu contatti reso esplicitamente visibile su sfondo bianco;
- dopo la lettura rubrica viene selezionato automaticamente il primo contatto reale;
- la barra messaggi viene mantenuta/aperta quando sono disponibili i contatti;
- resta disponibile la voce "Tutti i messaggi" per consultare tutte le conversazioni;
- per inviare una risposta deve essere selezionato un contatto specifico.


## Versione 1.15.2 — messaggi non letti

- contatore messaggi nell'header destro aumentato a `FontSize=26` e `Bold`;
- il contatore mostra **solo i messaggi ricevuti non letti**, non lo storico totale;
- il contatore diventa rosso (`#D32F2F`) quando esiste almeno un messaggio non letto;
- torna grigio quando il numero di non letti è zero;
- nel menu dei contatti compare il numero di non letti accanto al nome, ad esempio:
  `GaucsFig2 (3 non letti)`;
- un messaggio ricevuto nella conversazione attualmente aperta viene considerato già letto;
- se la barra messaggi è chiusa oppure è selezionato un altro contatto, il messaggio incrementa i non letti;
- selezionando la conversazione di un contatto, i suoi messaggi pendenti vengono marcati come letti;
- la vista `Tutti i messaggi` non azzera automaticamente i non letti dei singoli contatti;
- riaprendo la barra destra viene marcata come letta la conversazione specifica già selezionata.


## Versione 1.15.3
- Rimossa la proprietà `ToolTipProperties.Text` dal `Label` del contatore non letti, non disponibile nella configurazione MAUI usata su Windows.
- Nessuna modifica alla logica dei messaggi non letti.


## Versione 1.16 — messaggi su canali MeshCore

La lista messaggi contiene ora sia contatti diretti sia canali configurati sul Companion USB.

### Lettura canali
- `CMD_GET_CHANNEL (0x1F)` per gli slot 0..7 (o il massimo dichiarato dal device);
- `RESP_CHANNEL_INFO (0x12)` per nome e stato dello slot;
- il canale 0 pubblico è incluso sempre;
- gli slot 1..7 vengono mostrati solo se configurati;
- il secret del canale NON viene conservato né mostrato dall'app.

Nel Picker:
- contatto: `GaucsFig1`
- canale: `# Public`, `# Operativo`, ecc.
- i non letti funzionano per entrambi.

### Invio canale
Usa `CMD_SEND_CHANNEL_TXT_MSG (0x03)`:
- txt_type = 0 (plain);
- channel index;
- timestamp Unix;
- testo UTF-8.

La UI accetta come conferma sia `RESP_CODE_SENT (0x06)` sia `RESP_CODE_OK (0x00)`,
per compatibilità con firmware/documentazione MeshCore differenti.

### Ricezione canale
Sono gestiti:
- `PACKET_CHANNEL_MSG_RECV (0x08)`
- `PACKET_CHANNEL_MSG_RECV_V3 (0x11)` con SNR

La coda messaggi continua a essere svuotata tramite:
- `PUSH_MESSAGES_WAITING (0x83)`
- `CMD_SYNC_NEXT_MESSAGE (0x0A)`

### Lunghezza testo
- DM: fino a 160 byte UTF-8;
- canale: limite calcolato come `160 - byte(nome nodo) - 2`;
- fallback prudenziale a 133 byte se SELF_INFO non è ancora disponibile.

### Non letti
Il contatore grande rosso e i badge `(N non letti)` includono ora anche i messaggi di canale.
Aprire uno specifico contatto/canale marca come letta solo quella conversazione.


## Versione 1.17 — reset tracce e scrollbar più larga

### Azzera tracce
Accanto a `Esporta tracce GPX` è presente il pulsante rosso `Azzera tracce`.

L'operazione richiede conferma e:
- cancella dalla memoria tutte le tracce live della sessione;
- rimuove dalla mappa le polilinee e i marker live;
- azzera le ultime coordinate dei contatti nella barra inferiore;
- lascia visibile la posizione del nodo USB;
- lascia invariati i GPX importati;
- NON cancella i CSV già scritti sul disco;
- apre una nuova sessione CSV per i punti ricevuti successivamente;
- può essere usata mentre il polling è attivo.

È stato aggiunto un contatore di generazione per impedire che un vecchio aggiornamento
WebView già in coda riappaia sulla mappa dopo il reset.

### Scrollbar sidebar
La scrollbar verticale sinistra:
- resta impostata su `Visible/Always`;
- passa da circa 16 px a **21 px**, cioè 5 px più larga.


## Versione 1.17.1 — scrollbar sinistra sempre visibile

Correzione Windows della scrollbar verticale della sidebar sinistra.

La v1.17 aumentava correttamente lo spazio a 21 px, ma WinUI continuava ad applicare
l'auto-hide dell'indicatore quando il puntatore usciva dalla zona della scrollbar.

La v1.17.1:
- mantiene `VerticalScrollBarVisibility=Visible`;
- imposta la scrollbar nativa a 21 px;
- forza `IndicatorMode=MouseIndicator`;
- intercetta i cambi di `IndicatorMode` effettuati dal template WinUI;
- impedisce il ritorno automatico a `None`;
- forza `Visibility=Visible` e `Opacity=1`;
- applica la configurazione una sola volta dopo `Loaded`, con pochi retry iniziali
  per attendere il completamento del template;
- non reintroduce la scansione continua del visual tree che nelle versioni precedenti
  aveva causato instabilità delle sezioni.


## Versione 1.17.2 — correzione compilazione

Corretto un `#if WINDOWS` duplicato introdotto nella v1.17.1 nel blocco di configurazione
della scrollbar WinUI. Il blocco condizionale è ora correttamente bilanciato con `#endif`.

La logica della scrollbar della v1.17.1 resta invariata:
- larghezza 21 px;
- visibilità forzata;
- `IndicatorMode=MouseIndicator`;
- callback contro l'auto-hide WinUI.


## Versione 1.18 — scrollbar custom sempre visibile

La scrollbar nativa WinUI della sidebar sinistra non viene più usata graficamente,
perché Windows continua ad applicare l'auto-hide anche forzando `IndicatorMode`.

Nuova soluzione:
- colonna dedicata larga **21 px**;
- binario sempre visibile con sfondo `#CBD6E2`;
- cursore sempre visibile largo **13 px**, colore `#50667A`;
- il cursore cambia altezza in base al rapporto viewport/contenuto;
- il cursore segue la posizione verticale dello `ScrollView`;
- aggiornamento automatico durante scroll, resize e apertura/chiusura delle sezioni;
- scrollbar nativa del `ScrollView` impostata a `Never`, quindi non compare più sopra/sotto;
- rotellina mouse e touchpad continuano a funzionare normalmente.

Questa implementazione non dipende più dai VisualState della scrollbar WinUI.


## Versione 1.18.1 — scrollbar custom trascinabile

La barra custom permanente introdotta nella 1.18 è ora interattiva.

- il thumb può essere trascinato verticalmente con il mouse;
- il movimento del thumb viene convertito nella corrispondente posizione dello `ScrollView`;
- il cursore resta sempre visibile;
- rotellina e touchpad sul contenuto continuano a funzionare;
- binario 21 px e thumb 13 px restano invariati.


## Versione 1.18.2 — drag mouse nativo WinUI

Corretto il trascinamento della scrollbar custom su Windows.

La v1.18.1 usava `PanGestureRecognizer`, che può non ricevere il drag del mouse desktop
come un normale controllo scrollbar.

La v1.18.2 usa direttamente gli eventi WinUI del thumb:
- `PointerPressed`
- `PointerMoved`
- `PointerReleased`
- `PointerCanceled`
- `PointerCaptureLost`

Inoltre:
- il thumb cattura il puntatore durante il trascinamento;
- barra `ZIndex=100`;
- thumb `ZIndex=101`;
- `IsHitTestVisible=true` forzato anche sul controllo WinUI nativo;
- il movimento viene calcolato rispetto al binario completo;
- `PanGestureRecognizer` resta solo come fallback per piattaforme non Windows.

La barra resta sempre visibile.


## Versione 1.19 — MeshCore Companion via BLE

L'app ora può comunicare con un dispositivo MeshCore Companion tramite:
- USB/seriale, come nelle versioni precedenti;
- Bluetooth Low Energy (BLE).

### BLE MeshCore Companion
UUID ufficiali:
- Service: `6E400001-B5A3-F393-E0A9-E50E24DCCA9E`
- RX app -> dispositivo: `6E400002-B5A3-F393-E0A9-E50E24DCCA9E`
- TX dispositivo -> app: `6E400003-B5A3-F393-E0A9-E50E24DCCA9E`

Sul BLE viene trasmesso direttamente il frame Companion, senza il framing USB
`< + uint16 length + payload`.

### Interfaccia
Nella sidebar è stata aggiunta la sezione `MESHCORE BLE`:
1. `Scansiona` cerca i dispositivi che pubblicizzano il servizio MeshCore Companion;
2. il Picker mostra i dispositivi trovati;
3. `Connetti BLE` apre il collegamento GATT;
4. vengono cercate RX e TX;
5. le notifiche TX vengono abilitate;
6. l'app invia quindi `CMD_APP_START` e continua con la stessa inizializzazione
   usata via USB.

USB e BLE sono mutuamente esclusivi: è attiva una sola connessione MeshCore alla volta.

### Funzioni condivise
Una volta connesso via BLE, il resto dell'app utilizza lo stesso Companion Protocol:
- contatti;
- polling GPS/telemetria;
- posizione del nodo USB (quando il firmware la espone tramite SELF_INFO; via BLE
  la stessa informazione è ora trattata come posizione del nodo Companion);
- messaggi diretti;
- canali;
- GPX/CSV;
- mappe.

### Chiusura
Il popup di chiusura esistente ora distingue USB e BLE e attende la chiusura
del trasporto MeshCore attivo prima di consentire la terminazione.

### Dipendenza BLE
È stato aggiunto `Plugin.BLE 3.2.1`, compatibile con MAUI e con i target
Windows/macOS usati dal progetto.


## Versione 1.19.2 — stabilizzazione BLE
- rilevamento della perdita della connessione BLE;
- rimozione della sottoscrizione BLE durante lo shutdown;
- target Mac Catalyst allineato al profilo BLE del package;
- aggiornamento delle note licenza di Plugin.BLE.

## GPS T1000e a cinque decimali

Questa versione include il decoder per il firmware personalizzato `t1000e_sensor_gps5`.
Per il protocollo e la compatibilità consultare `CUSTOM_MESHCORE_GPS5.md`.


## Diagnostica telemetria GPS5 (1.19.7)

La versione 1.19.7 aggiunge sotto la mappa la sezione espandibile **DIAGNOSTICA TELEMETRIA / GPS5**.
Il pannello mostra il frame MeshCore 0x8B completo in HEX, il payload CayenneLPP, il GPS standard,
i valori ricevuti sui canali GPS5 250 e 251, le coordinate finali utilizzate dall'app e i campi LPP decodificati.

Il pannello si aggiorna a ogni risposta telemetrica, anche quando il pacchetto non contiene un GPS valido
o proviene da un contatto non riconosciuto. In questo modo è possibile distinguere una mancata trasmissione
dei canali GPS5 da un problema di decodifica o di ricostruzione delle coordinate.
