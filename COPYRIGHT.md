# Copyright and licensing

GDCompanion

Copyright (C) 2026 BunniBranch and contributors.

BunniBranch is the maintainer's public GitHub username, not a claim of
registered-company status.

Except where a file or component carries a different notice, the original
Companion source code, documentation and artwork are offered under the GNU
General Public License, version 3 only (SPDX: `GPL-3.0-only`), to the extent
copyright and licensable rights exist. The full, unmodified license is in
[LICENSE](LICENSE).

This program is free software: you can redistribute it and/or modify it under
the terms of the GNU General Public License as published by the Free Software
Foundation, version 3 of the License.

This program is distributed in the hope that it will be useful, but WITHOUT ANY
WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR
A PARTICULAR PURPOSE. See the GNU General Public License for more details.

GPLv3 permits commercial use and redistribution subject to its conditions.
No noncommercial restriction or later-version permission is added here.

## Third-party components and game material

MinHook and its bundled disassembler retain their upstream BSD notices. Pirata
One retains its SIL Open Font License. See
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). This project does not claim
ownership of these components or replace their individual license notices.

The original app artwork/icon was generated using OpenAI tools at the project
owner's direction; this notice does not assert exclusive copyright over purely
AI-generated elements or grant rights belonging to others.

Grim Dawn, its game content, and third-party mod content are not relicensed by
this project. No extracted game catalog is distributed. GDCompanion is
an unofficial community tool, not affiliated with or endorsed by Crate Entertainment.

## Corresponding source

Distribute the matching `GDCompanion-v<version>-source.zip` alongside the
Windows ZIP, with equally accessible download links. It contains the project
source, bundled dependencies, artwork sources, build scripts and notices. Do not
publish a binary-only release. The build instructions are in [README.md](README.md).

The 2.3.87 release adds this licensing declaration and release packaging/privacy
changes on September 17, 2026. Contributor changes should retain relevant notices
and record what changed and when in version control or release notes.

## GDCompanion Linux (GDCL): a modified version

GDCompanion Linux (GDCL) is a **modified version** of GDCompanion 2.3.94 (Windows) by
BunniBranch, released under the same GPL-3.0-only (GPLv3 section 5a). The first change was made
on 2026-09-26. The changes include: a port of the application to Linux with Avalonia, loading
the game bridge into Grim Dawn under Proton through a small Wine helper, TCP instead of named
pipes between app and bridge, a second game module (`GDCompanionExt`), an updater, many new
pages and tools (see [CHANGELOG.md](CHANGELOG.md), one entry per update) and tests. Every change
is recorded in the version control history with its date and author. See [AUTHORS.md](AUTHORS.md).

The Linux modifications were written by Claude (an AI model by Anthropic) at the direction of
Nimbus. This notice does not assert exclusive copyright over purely AI-generated elements. The
modifications are offered under GPL-3.0-only like the rest of the work. The original copyright
notice of BunniBranch stays in force for the original parts.

Corresponding source of a GDCL release: the source repository at the tag of that release. Every
binary of a release is built from that tag. A source archive of the tag is published next to
the binaries. Do not publish a binary-only release.
