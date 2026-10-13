// Logarithmic depth: depth = log2(1 + w) / log2(1 + far), written per pixel so huge triangles near the camera stay
// exact. Requires FRAME_CONSTANTS (LogDepthFactor).
#ifndef WINGSIM_CORE_DEPTH
#define WINGSIM_CORE_DEPTH

float LogDepth(float viewDepth)
{
    return log2(max(1e-6, 1.0 + viewDepth)) * LogDepthFactor;
}

#endif
