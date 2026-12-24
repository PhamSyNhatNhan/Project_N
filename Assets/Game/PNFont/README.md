# Philosopher

Bundled normal styles: Regular (400) and Bold (700), unmodified TTFs from
https://github.com/google/fonts/tree/main/ofl/philosopher.
Copyright and SIL Open Font License 1.1: OFL.txt.

Resources/PNFont is nested here so the Title and the pre-content default loading
screen can load the fonts before the content registry is available. No OS font
installation, network request, global theme or TextSettings change is needed.

Used by the title and default loading screen (PNTitleLoadingFonts), the menus (PNMenuFonts)
and the settings, character screen, bag, run screens and PC key labels, which load it for
their own root. The asset filenames identify weights; no synthetic bold.

A text that sets no font of its own (HUD numbers, lobby, pause menu buttons, notices) gets
the complete Liberation Sans that Assets/Resources/UI/Combat/RuntimeTheme.tss names
(Assets/TextMesh Pro/Fonts/LiberationSans.ttf). Do not remove that rule: the font Unity
packs as the default is a cut of the same face without 94 of the 134 Vietnamese letters. It
borrows them from the device's fonts, and on a phone they once stayed blank for a whole
start. A new font of the interface must hold every letter of the texts itself; the check is
Tests/EveEngine/PNInterfaceFontTests.cs.
