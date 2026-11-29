# Legacy Pokémon HOME formats (data versions 1–3)

Readers for the HOME data structures before version 4 (`.ph1`/`.eh1` to `.ph3`/`.eh3` dumps).
PKHeX.Core reads only the current version (`PKH`, version 4).

Ported from [HOME-Live-Plugin](https://github.com/Manu098vm/HOME-Live-Plugin)
(`HomeLive.Core/Classes/Legacy`, commit f331cbc), Copyright © Manu098vm, GPL-3.0, itself
derived from earlier PKHeX versions of `PKH` (GPL-3.0, the PKHeX contributors). Changes: the
namespace, and PH1's SWSH availability check reading PKHeX's personal table directly.
