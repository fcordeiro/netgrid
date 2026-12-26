# Graph Report - netanalysis  (2026-12-26)

## Corpus Check
- cluster-only mode — file stats not available

## Summary
- 1214 nodes · 3960 edges · 50 communities (35 shown, 15 thin omitted)
- Extraction: 96% EXTRACTED · 4% INFERRED · 0% AMBIGUOUS · INFERRED: 171 edges (avg confidence: 0.8)
- Token cost: 0 input · 0 output

## Graph Freshness
- Built from commit: `5b0873e0`
- Run `git rev-parse HEAD` and compare to check if the graph is stale.
- Run `graphify update .` after code changes (no API cost).

## Community Hubs (Navigation)
- Community 0
- Community 1
- Community 2
- Community 3
- Community 4
- Community 5
- Community 6
- Community 7
- Community 8
- Community 9
- Community 10
- Community 11
- Community 12
- Community 13
- Community 14
- Community 15
- Community 16
- Community 17
- Community 18
- Community 19
- Community 20
- Community 21
- Community 22
- Community 23
- Community 24
- Community 25
- Community 26
- Community 27
- Community 28
- Community 29
- Community 30
- Community 31
- Community 32
- Community 33
- Community 34
- Community 35
- Community 36
- Community 37
- Community 38
- Community 39
- Community 40
- Community 41
- Community 42
- Community 43
- Community 44
- Community 46
- Community 47
- Community 48

## God Nodes (most connected - your core abstractions)
1. `Item` - 79 edges
2. `MainWindow` - 58 edges
3. `Usb` - 49 edges
4. `Maintenance` - 41 edges
5. `NetGrid` - 41 edges
6. `DnsSet` - 39 edges
7. `Report` - 38 edges
8. `Threats` - 35 edges
9. `Shield` - 33 edges
10. `Recover` - 33 edges

## Surprising Connections (you probably didn't know these)
- `AboutScene` --inherits--> `Animated`  [EXTRACTED]
  src/About.cs → src/Controls.cs
- `BarsView` --inherits--> `Animated`  [EXTRACTED]
  src/Boards.cs → src/Controls.cs
- `DnsBars` --inherits--> `Animated`  [EXTRACTED]
  src/DnsView.cs → src/Controls.cs
- `Beam` --inherits--> `Animated`  [EXTRACTED]
  src/Visuals.cs → src/Controls.cs
- `DiskMapView` --inherits--> `Animated`  [EXTRACTED]
  src/Visuals.cs → src/Controls.cs

## Import Cycles
- None detected.

## Communities (50 total, 15 thin omitted)

### Community 1 - "Community 1"
Cohesion: 0.05
Nodes (18): EventsView, LanView, Animated, DiskMapPanel, IHasDonut, Donut, LiveDonut, RecoverPanel (+10 more)

### Community 2 - "Community 2"
Cohesion: 0.07
Nodes (14): Config, Far, Near, DnsHost, Good, Ip, DnsSaved, DnsSet (+6 more)

### Community 3 - "Community 3"
Cohesion: 0.12
Nodes (5): Bar, Power, Item, Quarantine, Folder

### Community 4 - "Community 4"
Cohesion: 0.09
Nodes (4): PathView, Trace, MainWindow, Ui

### Community 5 - "Community 5"
Cohesion: 0.15
Nodes (5): Fs, Lost, Rec, Recover, Volume

### Community 7 - "Community 7"
Cohesion: 0.09
Nodes (9): Extra, P, Perf, Use, MemStatus, SystemInfo, DonutData, ViewData (+1 more)

### Community 8 - "Community 8"
Cohesion: 0.11
Nodes (20): add(), ck(), conn(), down(), ip(), tcp(), udp(), write() (+12 more)

### Community 9 - "Community 9"
Cohesion: 0.16
Nodes (4): Disc, Pal, Motion, DiskMapView

### Community 10 - "Community 10"
Cohesion: 0.12
Nodes (4): Entry, Proc, Sig, Threats

### Community 11 - "Community 11"
Cohesion: 0.13
Nodes (5): Boot, Prog, RegChange, RegFix, Folder

### Community 12 - "Community 12"
Cohesion: 0.10
Nodes (12): Mark, Change, Crash, History, Problem, Ev, UpdateInfo, Updater (+4 more)

### Community 13 - "Community 13"
Cohesion: 0.11
Nodes (4): Maintenance, RbInfo, Target, TokPriv

### Community 14 - "Community 14"
Cohesion: 0.15
Nodes (3): PI, SI, Unelevated

### Community 15 - "Community 15"
Cohesion: 0.13
Nodes (6): LanDevice, Lan, Known, LinkInfo, IsWifi, NetInfo

### Community 16 - "Community 16"
Cohesion: 0.15
Nodes (6): Link, Rule, Shield, Saved, Tools, Vendor

### Community 17 - "Community 17"
Cohesion: 0.18
Nodes (5): AutoStart, Row, Step, Undo, Saved

### Community 18 - "Community 18"
Cohesion: 0.24
Nodes (3): PdfDoc, ReportPdf, Run

### Community 19 - "Community 19"
Cohesion: 0.18
Nodes (3): Latency, Module, Row

### Community 20 - "Community 20"
Cohesion: 0.11
Nodes (22): AdminText, B, Bar, BtnClose, BtnMax, BtnMin, Glow, Grid (+14 more)

### Community 21 - "Community 21"
Cohesion: 0.16
Nodes (14): Games, DiskInfo, DnsStats, EndpointResult, MachineInfo, PingStats, Answered, LossPct (+6 more)

### Community 22 - "Community 22"
Cohesion: 0.12
Nodes (6): AboutScene, BarsView, Top, Music, Enabled, Playing

### Community 23 - "Community 23"
Cohesion: 0.18
Nodes (3): NatInfo, NetTests, Section

### Community 24 - "Community 24"
Cohesion: 0.18
Nodes (10): Ctx, Diagnosis, Finding, Hop, Isp, Link, None, Pc (+2 more)

### Community 25 - "Community 25"
Cohesion: 0.25
Nodes (3): DiskMap, Ext, Result

### Community 26 - "Community 26"
Cohesion: 0.16
Nodes (8): Sev, Crit, Info, Ok, Warn, ReportHtml, DefaultFolder, Technical

### Community 28 - "Community 28"
Cohesion: 0.18
Nodes (8): Ata(), Dev(), Disk(), Lat(), New-List(), NvDisk(), Slow(), T()

### Community 30 - "Community 30"
Cohesion: 0.24
Nodes (3): Key, Parts, Laptop

### Community 32 - "Community 32"
Cohesion: 0.18
Nodes (11): Agg, CaptureStats, IdlePct, Incomplete, LoadPct, Retrans, RetransPct, Segs (+3 more)

### Community 33 - "Community 33"
Cohesion: 0.18
Nodes (6): Result, Util, BaseDir, IsAdmin, Now, Session

### Community 35 - "Community 35"
Cohesion: 0.29
Nodes (3): BadDrivers, File0, Rule

### Community 37 - "Community 37"
Cohesion: 0.20
Nodes (6): Tshark, Available, Dir, Env, Exe, Policy

### Community 38 - "Community 38"
Cohesion: 0.27
Nodes (5): Assert-Virtual(), Call(), Check(), Say(), Test-Recovery()

### Community 40 - "Community 40"
Cohesion: 0.31
Nodes (3): Tool, Page, Beam

### Community 42 - "Community 42"
Cohesion: 0.36
Nodes (3): Base(), New-T(), Ping()

### Community 47 - "Community 47"
Cohesion: 0.33
Nodes (6): ScanEngine, StageState, Done, Running, Skipped, Waiting

## Knowledge Gaps
- **67 isolated node(s):** `Donut`, `Donut`, `Folder`, `Due`, `Exe` (+62 more)
  These have ≤1 connection - possible missing edges. (Counts symbols only; 176 node(s) total have ≤1 connection when file, concept and rationale nodes are included.)
- **15 thin communities (<3 nodes) omitted from report** — run `graphify query` to explore isolated nodes.

## Suggested Questions
_Questions this graph is uniquely positioned to answer:_

- **Why does `MainWindow` connect `Community 4` to `Community 0`, `Community 1`, `Community 2`, `Community 40`, `Community 9`, `Community 12`, `Community 46`, `Community 16`, `Community 20`, `Community 21`, `Community 22`?**
  _High betweenness centrality (0.084) - this node is a cross-community bridge._
- **What connects `Donut`, `Donut`, `Folder` to the rest of the system?**
  _67 weakly-connected nodes found - possible documentation gaps or missing edges._
- **Should `Community 0` be split into smaller, more focused modules?**
  _Cohesion score 0.10889192886456908 - nodes in this community are weakly interconnected._
- **Why does `Report` connect `Community 21` to `Community 32`, `Community 3`, `Community 4`, `Community 12`, `Community 44`, `Community 15`, `Community 18`, `Community 23`, `Community 24`, `Community 26`, `Community 29`?**
  _High betweenness centrality (0.042) - this node is a cross-community bridge._
- **Should `Community 1` be split into smaller, more focused modules?**
  _Cohesion score 0.052943354313217325 - nodes in this community are weakly interconnected._
- **Why does `Usb` connect `Community 6` to `Community 0`, `Community 3`, `Community 11`, `Community 14`, `Community 25`?**
  _High betweenness centrality (0.029) - this node is a cross-community bridge._
- **Should `Community 2` be split into smaller, more focused modules?**
  _Cohesion score 0.06538461538461539 - nodes in this community are weakly interconnected._