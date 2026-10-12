// Sanitising of values written to temporal histories (TAA, cloud reconstruction, near cloud medium). A history
// feeds itself: one NaN or Inf (an fp16 overflow in an additive pass, a division by a vanishing transmittance,
// uninitialised memory sampled at a target's border) stays in it for good and spreads through the bilinear
// and bicubic lookups into streaks across the frame. Every history write therefore passes through Finite():
// the range test is false for NaN and for ±Inf, which become 0, and the clamp also catches GPUs that
// compile the test away under fast-math (on NVIDIA max(NaN, 0) returns 0).

#ifndef FINITE_FXH
#define FINITE_FXH

float4 Finite(float4 c, float4 lo, float4 hi)
{
    // A select, not a multiply: NaN · 0 is still NaN.
    float4 r = float4(abs(c.x) <= 1.0e30 ? c.x : 0.0, abs(c.y) <= 1.0e30 ? c.y : 0.0,
                      abs(c.z) <= 1.0e30 ? c.z : 0.0, abs(c.w) <= 1.0e30 ? c.w : 0.0);
    return clamp(r, lo, hi);
}

#endif
