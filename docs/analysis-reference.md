# Analysis reference

## Capture settings

Use `config.json` beside the executable. Overrides on the command line take precedence. The TUI also reads its saved profile between those two sources. Use distinct WSJT-X IDs for `ReceiverA:Id` and `ReceiverB:Id`, and use `ReceiverA:Label` and `ReceiverB:Label` to identify the receive setups in the report. The capture profile can also record antenna, receiver, feed line, gain and filters, and notes for each side.

| Setting | Default | Meaning |
| --- | --- | --- |
| `Server:Address` and `Server:Port` | `127.0.0.1:2237` | Listener address and UDP port. A multicast address joins the corresponding group. |
| `OutputDirectory` | `sessions` | Parent folder for new capture directories. |
| `CaptureDuration` | Blank | Run until stopped. A duration from one second to 30 days enables a timed stop. |
| `ReceiverTimeoutSeconds` | 90 | Time without a packet before that receiver is considered inactive. |
| `SignalFrequencyToleranceHz` | 40 | Maximum decoded RF frequency difference between matching reports. |
| `AmountOfSecondsInBufferWithNoMatchIsUncorrelated` | 30 | Maximum difference between packet receipt timestamps for a pair. |
| `IsCorrelatedDecodeWiggleTimeInSeconds` | 2 | Maximum distance from the nominal UTC slot start, capped below half the transmission period. |
| `IncludeLowConfidence` | `false` | By default, flagged shared pairs contribute to coverage and are excluded from paired SNR. Unpaired low-confidence decodes are also excluded. |
| `StationGrid` | Blank | Local Maidenhead grid. When blank, Compare can infer the grid if both receivers consistently report the same one. |
| `SessionLabel` and `ComparisonNotes` | Receive setup comparison and blank notes | Title and notes for this experiment. |

FT8, FT4, and WSPR have fixed periods. FST4, MSK144, and Q65 use a supported period supplied by WSJT-X status. WSPR matching uses the transmitted callsign, grid, reported power, and decoded RF frequency. The timeline shows status-based coverage. Each included reception also needs stable, matching receive status for its full nominal transmission slot.

The `report` command accepts `--SignalFrequencyToleranceHz`, `--PairingWindowSeconds`, `--DecodeTimeToleranceSeconds`, `--IncludeLowConfidence`, `--StationGrid`, and `--ComparisonNotes`. Report overrides apply only to the regenerated analysis. The `compare` command reads the original capture settings from each journal.

## Analysis CSV

The CSV has one row per comparable reception. Use `Outcome` for decode coverage and filter `UsedForPairedSnr=true` for the report’s paired SNR sample. Select a common band, mode, and dial frequency when comparing runs. Use comparable listening time from the report if you need a rate denominator.

| Columns | Meaning |
| --- | --- |
| `SessionStartedUtc`, `SessionLabel`, `ReceiverGrid`, `AClientId`, `ASetup`, `BClientId`, `BSetup` | Capture identity, station grid, and receiver assignments. |
| `SlotUtc`, `Band`, `Mode`, `Submode`, `PeriodSeconds`, `FastMode`, `DialFrequencyHz` | Nominal UTC transmission start and comparison tuning. |
| `Outcome`, `UsedForPairedSnr` | Shared or exclusive coverage and eligibility for paired SNR. |
| `NormalizedMessage`, `TransmitterGrid`, `DistanceKm`, `InitialBearingDegrees` | Matching text and the path used by the report. A coincident grid has zero distance and an empty bearing. |
| `WsprTxPowerDbm`, `AWsprDriftHz`, `BWsprDriftHz` | WSPR-reported power and drift. Empty for other modes. |
| `SnrDeltaDb`, `TimingDeltaSeconds`, `FrequencyDeltaHz`, `ReceiptDeltaMilliseconds` | Shared-pair measurements expressed as B minus A. |
| `ADecodeUtc`, `AReceivedUtc`, `AMessage`, `ATxCallsign`, `AAddressedCallsign`, `ATxGrid`, `AExchange`, `AQsoState` and matching B columns | Original decode and receipt timestamps, decoded message, and parsed fields. WSPR supplies structured fields and leaves message, exchange, and QSO state empty. |
| `ASnrDb`, `ATimingOffsetSeconds`, `ADecodedFrequencyHz`, `AAudioOffsetHz`, `ALowConfidence` and matching B columns | Receive measurements, including decoded RF frequency and the signed offset from the dial. |

The CSV uses UTF-8, comma-separated fields, ISO 8601 UTC timestamps, and decimal points. Blank measurements indicate missing or inapplicable data. Import text fields as text. A protective leading apostrophe may be added to text that could be treated as a spreadsheet formula. A literal leading apostrophe is doubled. A programmatic importer can remove one leading apostrophe from affected text columns. The journal retains the original data.

## Capture storage

The app appends observations to the journal during capture. When you stop, it drains accepted packets before writing the final marker. Compare can rebuild derived outputs from an interrupted journal. For journals of at least 16 MiB, report replay sorts observations in a temporary SQLite database to limit how many decoded observations the app holds in memory.
