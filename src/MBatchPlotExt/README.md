# MBatchPlotExt（批量打印）

Rebuilds M-BatchPlot V20260808A as a Duotab extension. The original core is a native C++ ARX that can't be decompiled into usable source, so this version is reimplemented from the help manual (BPHelp.pdf), the UI strings and the decompiled .NET part (Mpr2.exe: iTextSharp merge + bookmarks).

## v1.0.0 (2026-11-26) Stage 1

| Command | Function |
| --- | --- |
| MBPONE | Single sheet to file: pick two points, or press Tab to select objects instead; press S for settings |
| MBPBATCH | Batch to file (general): finds rectangles, blocks and xrefs as frames, removes duplicates and nested frames, then shows an editable list. Press Enter without selecting to traverse model space and layouts |
| MBPEXEC | Internal command for running the print in command context |

- Output: PDF / DWF / PNG / JPG (PLT is currently output through the DWF6 driver)
- Paper size = frame size ÷ scale, matched to the closest PC3 paper size. Margin: a positive value enlarges the paper, a negative value shrinks the scale
- List panel: edit file names and scales, multi-select delete, move rows up and down, click the 打印比例 header to change all scales at once, right-click for paper statistics
- PDF merge: iTextSharp (same version as the original, 5.5.13.1), one bookmark per sheet
- Settings are saved in %APPDATA%\MBatchPlotExt\settings.ini; trace log in %TEMP%\MBatchPlotExt_trace.log

Deployment: copy MBatch​Plot.dtx to extensions\, and itextsharp.dll to the Duotab root folder.

## v1.1.0 (2026-11-26) Stage 2: frame type

| Command | Function |
| --- | --- |
| MBPFRAME | Frame info entry: new / delete / import / export (frames.xml). Pick frame block (dynamic blocks use effective name), pick A–F info boxes, sort level, naming rule ABCDEFT (AA = literal A), optional print-range adjustment, copy from an existing frame (bottom-right anchored) |
| MBPFBATCH | Batch to file (frame type): reads Text/MText/attributes in each info box, names by rule, sorts by level then drawing no., duplicates in red, header click = renumber / set rev / set date / set scale, write-back to drawing, export catalog / file list (CSV for Excel), paper stats, print or merge PDF |

Not done yet: batch printing to paper, signatures and stamps, DWG splitting, auxiliary tools, auto-centering of frame info.
