# Notices

Subcontractor is under the GPL-3.0 (see LICENSE). Parts of it follow methods from other mods, which are under the MIT licence:

- **Anarchy** by yenyang, Copyright (c) 2024 yenyang, https://github.com/yenyang/Anarchy.
  The even slope of `build_road` (`src/GeoBuild.cs`, `Grade`) follows the method of Anarchy's constant slope: points along the road get the elevation that puts them on one ramp. No code was copied.
- **Mert's ToolBox** by Flashbond, Copyright (c) 2026 Mert Ener, https://github.com/Flashbond/Mert-s-ToolBox.
  `build_shape` (`src/Shapes.cs`) follows its method: roads worked out as the sub-roads of a stamp prefab made while the game runs, placed as a stamp. The circle and spiral curves are adapted from its `ShapeToolSystem.BuildShapeSubNets` and `HelixToolSystem.BuildHelixSubNets`.

The guide `guides/Interchanges.md` was written in our own words, with facts from the Wikipedia articles [Interchange (road)](https://en.wikipedia.org/wiki/Interchange_(road)) and [Grade separation](https://en.wikipedia.org/wiki/Grade_separation). Its curve sizes start from the numbers in the Steam guide [Advanced Interchange Geometry](https://steamcommunity.com/sharedfiles/filedetails/?id=495789494) by Koesj.

The guides `guides/Road design.md` and `guides/City layout.md` were written in our own words, for this game. `Road design.md` uses facts from *A Policy on Geometric Design of Highways and Streets* (AASHTO, 2001) and the *Manual on Uniform Traffic Control Devices* (US Federal Highway Administration, 2009). `City layout.md` uses ideas from *Town Planning in Practice* (Raymond Unwin), *Garden Cities of To-morrow* (Ebenezer Howard), *Manual for Streets* (UK Department for Transport, 2007) and the *Global Street Design Guide* (Global Designing Cities Initiative). None of them is copied, and none of their publishers has anything to do with this mod.

The MIT licence of those two mods:

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
