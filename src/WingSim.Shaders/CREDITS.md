# Third-party shader code

## AMD FidelityFX Super Resolution 1

`Passes/PostFsr.fx` ports the non-packed 32-bit EASU (edge-adaptive spatial upsampling) and RCAS (robust
contrast-adaptive sharpening) paths of `ffx-fsr/ffx_fsr1.h` from https://github.com/GPUOpen-Effects/FidelityFX-FSR
(Timothy Lottes, AMD, 2021) to SM 6.0. Changes: exact reciprocals in place of the bit-trick approximations (guarded
where the original relied on their finite result for 0), and AMD's reversible tonemap around the passes for the
linear HDR input.

```
Copyright (c) 2021 Advanced Micro Devices, Inc. All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.  IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

## SMAA

`Passes/PostSmaa.fx` adapts `SMAA.hlsl` (MIT); the licence and the lookup tables are in
`src/WingSim.Engine/Graphics/Post/Smaa/CREDITS.md`.
