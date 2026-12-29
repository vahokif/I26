# Fonts of the text redraws

The faces `tools/text-redraws.py` letters an HD texture pack's small lettering with, each matched against the original's
painted letters (the same cap height). They are used only by the tools, on your own machine; nothing here is loaded by the
game, and a pack made with them names them in its `pack.json` and `ATTRIBUTION.txt`.

**No font file is in the repository.** `fonts.json` names each free face's file, author, licence, a download URL pinned to
one commit of its source (https://github.com/google/fonts; D-DIN Condensed Bold from Datto's own repository,
https://www.datto.com/fonts/d-din) and the file's SHA-256. The tools download a face the first time they need it into
`I26_FONTS_DIR` (default `~/.cache/i26/fonts`), check its hash, and use the copy from then on; put the files there yourself
to work offline. **Their licences are not the project's:** each is under the SIL Open Font License 1.1, except Permanent
Marker, under the Apache License 2.0; the licence texts are beside each font in its source.

Arial is not free: it is taken from the machine's own fonts (Windows' Fonts folder; the Microsoft core fonts on Linux;
macOS's Supplemental fonts), or from a folder `I26_ARIAL_DIR` names, and never copied into the repository or a pack.

| Face | Copyright | Used for |
| --- | --- | --- |
| Alfa Slab One | The Alfa Slab One Project Authors (JM Sole), Reserved Font Name "Alfa Slab" | the Dover's blue and white scheme (T09's chased car): CRACK, NEMESIS, XYZZY |
| Anton | The Anton Project Authors (Vernon Adams) | the licence plates (the Piranha's CHAMP, dented too, and the AI cars' tails); the Giant Robot billboard's GIANT ROBOT (`ao_1sg_7`) |
| Archivo Black | The Archivo Black Project Authors (Omnibus-Type) | the Giant Robot billboard's WORLD'S LARGEST (`ao_1sg_7`) |
| Nunito (variable, set to Black) | The Nunito Project Authors | the Giant Robot billboard's rounded small print (`ao_1sg_7`: 54 mi. Ahead, FOOD SOUVENIERS, TRUCKERS WELCOME, see the) |
| Bitter (variable, set to Bold or Black) | The Bitter Project Authors (Huerta Tipografica) | the Palomino's badge (PALOMINO: the Mustang's spaced serif capitals); the blue and white Dover's SPYCRAFT (Black) and STB badges |
| Comfortaa (variable, set to Bold) | The Comfortaa Project Authors (Johan Aakerlund) | the Piranha's badge ('rahna: the 'Cuda's upright rounded lowercase) |
| Cinzel (variable, set to Bold) | The Cinzel Project Authors (Natanael Gama) | the Cavera's badge (CAVERA) |
| D-DIN Condensed Bold | Datto Inc., Reserved Font Name "D-DIN Condensed" | the police cars' doors (VALDEZ COUNTY SHERIFF, NEW MEXICO STATE POLICE, TEXAS HIGHWAY TROOPER) |
| Permanent Marker | Font Diner (Apache 2.0) | the mission maps' hand lettering (a trial: T01, T02) |
| Archivo Narrow (variable, set to Bold) | The Archivo Narrow Project Authors (Omnibus-Type) | the speedometer's and tachometer's figures (the 3D dashes `zdash101/201/301/501`, `zspeedo6`, `ztach6`); the blue and white Dover's PYRO (Medium) |
| League Gothic (variable) | The League Gothic Project Authors (The League of Moveable Type) | the damage panel's maker's plate (`zsy_`: MR.DAMAGE) |
| Lobster | The Lobster Project Authors (Pablo Impallari), Reserved Font Name "Lobster" | (no longer used for 'rahna; kept for reference) |
| Mr Dafoe | Alejandro Paul (Sudtipos) | the maker's signature on the damage panel's plate (`zsy_`: by Ramone) |
| Arimo (variable, set to Bold) | The Arimo Project Authors (Steve Matteson) | the Fletcher & Sons warehouse's safety board and OFFICE (T08: `cy_1sg21`, `cy_1ofc1`); the compass's heading strip (`zcme`: N, NE, E ... at 700, the half points and the S at 600); no longer used for Control Configuration's page, now Arial like the rest of the menu art |
| Arial Bold (a system face: `"system": true`) | Monotype | Control Configuration's page in the HD menu art (`shellbg16`: the title, CONTROLS, and the buttons' words), in the original's own face as every retyped menu page is; the tool takes the machine's `arialbd.ttf` (Windows' Fonts folder, the Microsoft core fonts elsewhere) and stops with a message if there is none |
| Libre Caslon Text (variable, set to 550) | The Libre Caslon Text Project Authors (Pablo Impallari, Rodrigo Fuenzalida) | the Fletcher & Sons warehouse's name board (T08: `cy_1sg11`, a condensed old-style serif; Caslon's letter widths fall on the painted ones) |
| Overpass (variable, set to its weight) | The Overpass Project Authors (Red Hat) | the US road signs' lettering (an open interpretation of the FHWA highway series): the drafting tool's candidate for road signs (`tools/draft-text-redraws.py`) |
| Russo One | Jovanny Lemonad, Reserved Font Name "Russo" | the damage display's labels (`zsye`), the DOVER and PALOMINO badges, the blue and white Dover's JEFF |


`fonts.json` is what the tools read; `tools/test_text_redraws.py` checks every face is pinned, not in the repository, and loads.
