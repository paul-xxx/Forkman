# Headphone profiles: OPRA

`headphones.bin` is made from the OPRA database:
https://github.com/opra-project/OPRA

OPRA is an open, community-maintained directory of product information and EQ compensation
curves for headphones. It was started by Roon Labs.

* Source file: `dist/database_v1.jsonl`, commit `0b88ecd4e2bef7cf69fd5d50f1d06fb586c10865`, 2026-07-01.
* Licence of the source and of `headphones.bin`: Creative Commons Attribution-ShareAlike 4.0
  International (CC BY-SA 4.0), full text in [LICENSE.txt](LICENSE.txt),
  https://creativecommons.org/licenses/by-sa/4.0/
* Changes: the JSON Lines file was converted to a compact text format and compressed. Vendor
  artwork, product artwork and links were left out, numbers were rounded to three decimals.
  The profiles themselves were not tuned. The script is `tools/opra/pack.py`.
* `opra_logo.png` is the OPRA logo, scaled down. The player draws it in white. It is used only
  for attribution, as the OPRA project asks.

The MIT licence of the player's code does not cover this folder. If you change the data and pass
it on, it has to stay under CC BY-SA 4.0.

## Profile authors

The author of each profile is kept in the file and shown in the player next to the profile.

* **oratory1990**: 1342 profiles.
* **AutoEQ** (https://github.com/jaakkopasanen/AutoEq), also listed as Rtings/AutoEQ: 11252
  profiles, made from measurements by the people named in each profile. AutoEq is distributed
  under this licence:

```
MIT License

Copyright (c) 2018-2022 Jaakko Pasanen

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
