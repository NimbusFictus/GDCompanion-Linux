# Third-party notices

## Pirata One

The sidebar title embeds the unmodified Pirata One Regular font by Rodrigo
Fuenzalida and Nicolas Massi, obtained from
https://github.com/google/fonts/tree/4388740f91b3711400cb73881786935e37ad7dfd/ofl/pirataone.
Copyright (c) 2012, Rodrigo Fuenzalida, Nicolas Massi (www.taip.com.ar / abc.taip.com.ar),
with Reserved Font Name 'Pirata'. Licensed under the SIL Open Font License,
Version 1.1, separately from the application's GPLv3 license. The complete
license is included in `Assets/Fonts/OFL.txt` in the portable release and
`src/GrimDawnCompanion.App/Assets/Fonts/OFL.txt` in the source tree.

Unmodified font SHA-256:
`5347A2E155589ECF667D4B766613C8EE003EDDE9F83717FD24C09599A4B1ECC0`.

## MinHook 1.3.4

The native bridge statically links MinHook, the Minimalistic x86/x64 API Hooking
Library for Windows, from https://github.com/TsudaKageyu/minhook.

Copyright (C) 2009-2017 Tsuda Kageyu. Copyright (C) 2013-2025 MinHook contributors.

MinHook is distributed under the 2-clause BSD license. The complete upstream
license and author list are included with its source at:

- `src/ThirdParty/minhook/LICENSE.txt`
- `src/ThirdParty/minhook/AUTHORS.txt`

The portable build also includes the license as `MINHOOK-LICENSE.txt`.

## Linux fork: components of the Avalonia build

The Linux package (GDCompanion Linux) replaces the Windows UI with Avalonia and ships its own .NET
runtime. These components are licensed under the MIT license, separately from the application's GPLv3 license:

- **Avalonia** (Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Themes.Simple, Avalonia.Controls.DataGrid,
  Avalonia.Markup.Xaml.Loader and the packages they bring): Copyright 2013-2026 The AvaloniaUI Project.
  <https://github.com/AvaloniaUI/Avalonia>
- **SkiaSharp** (with the native Skia library, whose BSD-style notices are in
  `licenses/SkiaSharp-Skia-THIRD-PARTY-NOTICES.txt` of the package): Copyright (c) Microsoft Corporation. <https://github.com/mono/SkiaSharp>
- **HarfBuzzSharp** (with the native HarfBuzz text shaper, notices in
  `licenses/HarfBuzzSharp-HarfBuzz-THIRD-PARTY-NOTICES.txt`): Copyright (c) Microsoft Corporation.
  <https://github.com/mono/SkiaSharp>
- **.NET runtime and libraries** (the self-contained package contains them, notices in
  `licenses/dotnet-runtime-THIRD-PARTY-NOTICES.txt`): Copyright (c) .NET Foundation and
  Contributors. <https://github.com/dotnet/runtime>
- **Tmds.DBus.Protocol**: Copyright (c) Tom Deseyn. <https://github.com/tmds/Tmds.DBus>
- **MicroCom.Runtime**: Copyright (c) Nikita Tsukanov. <https://github.com/kekekeks/MicroCom>

MIT license text, valid for each of the items above with its own copyright line:

> Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
> documentation files (the "Software"), to deal in the Software without restriction, including without limitation
> the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and
> to permit persons to whom the Software is furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all copies or substantial portions of
> the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO
> THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
> AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF
> CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
> DEALINGS IN THE SOFTWARE.

`GDCompanionExt.dll` and `GrimDawnWineHelper.exe` are built with GCC for MinGW-w64 and contain parts of
its runtime: MinGW-w64 (ZPL 2.1 and other permissive licenses, full text in
[licenses/mingw-w64-runtime.txt](licenses/mingw-w64-runtime.txt)) and the GCC support libraries (GPLv3
with the GCC Runtime Library Exception).

The ARC v3 reader was independently implemented from the published container
layout and uses an in-project read-only LZ4 block decoder; it carries no runtime
third-party dependency.
