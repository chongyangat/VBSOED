# Vision simulation attribution

This module was implemented for Unity URP with reference to the algorithms in
[VARID-XR/VARID-plugin-ue4](https://github.com/VARID-XR/VARID-plugin-ue4/tree/9791949d57a7b85d89a3f72765e2e02e752185bd),
develop revision `9791949d57a7b85d89a3f72765e2e02e752185bd`.

VARID credits Joe Bacon / Make Transition Ltd for initial software engineering;
Dr Peter Jones / City University for the original OpenVisSim; Adam Davis and
David Gillespie / Foster + Partners Applied R+D; Francis Aish, formerly Foster +
Partners Applied R+D; and Epic Games for Megagrant funding. See the upstream
README for its original attribution and scope.

Reference algorithms: Gaussian pyramids (`VARIDGaussianBlurCS.usf`), Laplacian
bands (`VARIDLaplacianCS.usf`, `VARIDContrastReconstructCS.usf`), field gradients
and warp (`VARIDHeightMapCS.usf`, `VARIDNormalMapCS.usf`, `VARIDQuadPS.usf`),
inpainting (`VARIDInpainterInitialiseCS.usf`, `VARIDInpainterFillCS.usf`,
`VARIDInpainterFinaliseCS.usf`) and conditional pass scheduling
(`VARIDRendering.cpp`).

The new `VisionSimulationRendererFeature.cs`, `VisionSimulationRenderState.cs`
and `MosaicVisionSimulation.shader` are distributed as MPL-2.0 source files.
The license text accompanies this notice in `LICENSE-MPL-2.0.md`. Distributions
containing these covered files must retain their notices and provide their
corresponding covered source under MPL-2.0. This notice does not relicense the
whole application or its unrelated files.

The Unity implementation uses original integration code and a mobile algorithm
variant. It does not include Unreal Engine source or headers, upstream binary
assets, upstream patient profiles, `json.hpp`, or OpenVisSim GPL source.

Differences from VARID: three frequency bands rather than up to ten; an analytic
radial angular field rather than an arbitrary measured visual-field RBF map;
per-eye projection matrices rather than a linear FOV mapping; angular boundary
warp; bounded low-resolution jump-flood nearest-neighbour filling with colour
interpolation rather than sixteen neighbourhood diffusion steps. These methods
are not numerically equivalent to upstream VARID, nor validated patient models.

Unity URP shader includes and rendering APIs remain dependencies supplied under
their respective Unity package licenses; they are not vendored into this module.
