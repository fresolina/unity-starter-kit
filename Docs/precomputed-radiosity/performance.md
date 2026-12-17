# Precomputed Radiosity: measured performance

## 2026-12-17 Bake: search tree split by surface area, nearer branch first

Playground 3 (25,902 triangles, 45,677 texels, 1,024 rays a texel), dev laptop (16 logical cores), Editor in Release code
optimization, the bake without writing its data, one run each.

| Version | Bake |
| --- | --- |
| Median split, fixed traversal order | 128.5 s |
| Surface area split, nearer branch first, Moller-Trumbore and the box test in floats | 22.5 s |

On 2 million rays from the scene's surfaces both trees found the same hits at the same distances. 0.6 % named the other
of two triangles lying at exactly that distance, as where objects touch.
