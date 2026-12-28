# MeshCore Tracker — supporto GPS T1000e a 5 decimali

Questa versione è compatibile con il firmware personalizzato `t1000e_sensor_gps5`.

## Formato telemetria

Il GPS standard CayenneLPP (tipo `0x88`, canale 1) resta invariato. Il firmware aggiunge
due elementi standard Analog Input (tipo `0x02`):

- canale `250`: correzione di latitudine in unità di `0.00001°`;
- canale `251`: correzione di longitudine in unità di `0.00001°`.

I due valori sono interi con segno trasmessi con la scala CayenneLPP `0.01`. Il decoder
li applica solo quando entrambi sono presenti e validi. I nodi standard che non trasmettono
questi canali continuano a essere decodificati con il GPS a quattro decimali.

Il correttore tiene conto anche della conversione `float` effettuata dalla libreria
CayenneLPP nella serializzazione GPS, così non si perde il valore ai confini dei
quattro decimali.

## Visualizzazione e registrazione

Le coordinate dei sensori remoti sono mostrate e registrate in CSV con cinque decimali.
Le tracce GPX continuano a conservare la precisione numerica disponibile nel valore
`double` decodificato; le coordinate del nodo USB mantengono la loro formattazione separata.

## Compatibilità

- Firmware T1000e standard: continua a funzionare, con quattro decimali.
- Firmware T1000e GPS5: viene ricostruita la quinta cifra decimale.
- Altri nodi MeshCore: il decoder non applica correzioni in assenza dei canali 250 e 251.


MeshCore Tracker 1.19.7 aggiunge un pannello diagnostico espandibile sotto la mappa: frame 0x8B HEX completo, payload LPP HEX, canali GPS5 250/251, coordinate standard/finali e campi decodificati.
