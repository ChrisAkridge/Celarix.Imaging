# Canonical Draw Order for Binary Data

Let

$$
D={d_0,d_1,\dots,d_n}  
\subseteq {1,\dots,24}  
$$

be the finite set of supported bit depths, measured in bits per pixel.

Define

$$
L=\operatorname{lcm}(d_0,d_1,\dots,d_n),  
$$

and let the **basic block capacity** be

$$
B=8192L  
$$

bits.

Because every (d_k) divides (L), every (d_k) also divides (B). Thus a basic block represents an integral number of pixels at every supported bit depth.

For each (d_k\in D), define the number of pixels represented by one basic block as

$$
P_k=\frac{B}{d_k}.  
$$

Hence every basic block represents exactly (B) bits of source data, regardless of bit depth.

## Basic-block dimensions

For each (P_k), choose an integer factorization

$$
P_k=B_{w,k}B_{h,k}  
$$

whose dimensions are as close to square as possible, with width greater than or equal to height.

Formally, define

# $$
B_{h,k}
\max  
\left{  
x\in\mathbb N:  
x\mid P_k  
\land  
x\leq\sqrt{P_k}  
\right},  
$$

and then define

$$
B_{w,k}=\frac{P_k}{B_{h,k}}.  
$$

It follows that

$$
B_{w,k}\geq B_{h,k}  
$$

and

$$
B_{w,k}B_{h,k}=P_k.  
$$

Equivalently,

$$
B_{w,k}B_{h,k}d_k=B.  
$$

Thus $(B_{w,k}\times B_{h,k})$ is the unique landscape-oriented integer rectangle whose factor pair is nearest to a square.

A **basic block**, or **order-0 block**, at bit depth (d_k) therefore contains

$$
B_{w,k}\times B_{h,k}  
$$

data pixels.

Within a basic block, pixels are traversed in row-major order: left to right within each row, then from the top row to the bottom row.

## Basic-block borders

Every basic block is surrounded on all four sides by a solid border of thickness 2 pixels.

Its rendered outer dimensions are therefore

$$
W_{0,k}=B_{w,k}+4  
$$

and

$$
H_{0,k}=B_{h,k}+4.  
$$

The border does not represent source data and is not included in the basic block capacity (B).

## Higher-order blocks

For $(r\geq1)$, an **order-(r) block** consists of a $(32\times32)$ array of order-((r-1)) blocks.

Consequently, every order-(r) block contains

$$
32^2=1024  
$$

order-((r-1)) blocks.

By induction, an order-(r) block contains

$$
1024^r  
$$

basic blocks.

Since every basic block represents (B) bits, the source-data capacity of an order-(r) block is

$$
C_r=B\cdot1024^r  
$$

bits.

Each order-(r) block for $(r\geq1)$ is surrounded on all four sides by a solid border of thickness 4 pixels.

Within every order-(r) block, its $(32\times32)$ constituent order-((r-1)) blocks are traversed in row-major order: left to right within each row, then top to bottom.

This rule is applied recursively at every order.

Therefore, the complete draw order is uniquely determined by repeated row-major traversal down to the individual pixels of each basic block.

## Rendered dimensions

Let

$$
W_{r,k},H_{r,k}  
$$

denote the outer rendered dimensions of an order-(r) block at bit depth $(d_k)$.

For order 0,

$$
W_{0,k}=B_{w,k}+4,  
\qquad  
H_{0,k}=B_{h,k}+4.  
$$

For every $(r\geq1)$,

$$
W_{r,k}=32W_{r-1,k}+8,  
$$

$$
H_{r,k}=32H_{r-1,k}+8.  
$$

The factor of 32 arises from the $(32\times32)$ arrangement of child blocks, while the additional 8 pixels arise from the 4-pixel border on each pair of opposing sides.

Borders therefore affect rendered dimensions but do not affect the amount of represented source data.

## Border colors

Each block order is assigned a selected solid border color.

If borders are intended to identify block order unambiguously, the color assigned to each order must be distinct from the colors assigned to all other orders.

The basic-block border may likewise use a distinct color.

## Example

Let

$$
D={1,2,3,4,6,8,12,16,24}.  
$$

Then

$$
\operatorname{lcm}(1,2,3,4,6,8,12,16,24)=48,  
$$

so

$$
B=8192\cdot48=393,216  
$$

bits.

Since

$$
\begin{aligned}
393,216\text{ bits} \\
49,152\text{ bytes} \\
48\text{ KiB}
\end{aligned}
$$

every basic block represents exactly 48 KiB of source data.

For each bit depth,

$$
P_k=\frac{393,216}{d_k}.  
$$

The resulting dimensions are:

| Bit depth (d_k) | Pixels (P_k) | Basic-block dimensions (B_{w,k}\times B_{h,k}) | Aspect ratio |
| --------------: | -----------: | ---------------------------------------------: | -----------: |
|               1 |      393,216 |                                 (768\times512) |        (3:2) |
|               2 |      196,608 |                                 (512\times384) |        (4:3) |
|               3 |      131,072 |                                 (512\times256) |        (2:1) |
|               4 |       98,304 |                                 (384\times256) |        (3:2) |
|               6 |       65,536 |                                 (256\times256) |        (1:1) |
|               8 |       49,152 |                                 (256\times192) |        (4:3) |
|              12 |       32,768 |                                 (256\times128) |        (2:1) |
|              16 |       24,576 |                                 (192\times128) |        (3:2) |
|              24 |       16,384 |                                 (128\times128) |        (1:1) |

For example, at 1 bit per pixel,

$$
P=\frac{393,216}{1}=393,216  
$$

pixels, and

$$
393,216=768\cdot512.  
$$

At 24 bits per pixel,

$$
P=\frac{393,216}{24}=16,384  
$$

pixels, and

$$
16,384=128^2.  
$$

Because each increase in order multiplies the represented data by 1024, the corresponding capacities are:

$$
C_r=48\text{ KiB}\cdot1024^r.  
$$

Thus:

- order 0: ($48\text{ KiB}$)
- order 1: ($48\text{ MiB}$)
- order 2: ($48\text{ GiB}$)
- order 3: ($48\text{ TiB}$)
- order 4: ($48\text{ PiB}$)

More generally,

$$
C_r=48\cdot 2^{10r}\text{ KiB}.  
$$

## Canonical traversal

The resulting canonical traversal can be summarized recursively as follows.

For an order-0 block, visit its pixels in row-major order.

For an order-(r) block with $(r\geq1)$, visit its 1024 child blocks in row-major order and recursively traverse each child before proceeding to the next.

This defines a total order on every represented pixel and, consequently, on every represented source bit once the bit ordering within a pixel is specified.

The geometric representation is therefore deterministic given:

1. the supported bit-depth set ($D$);
2. the selected bit depth ($d_k$);
3. the source data;
4. the bit ordering used within each pixel;
5. the border colors assigned to each block order.
## Partial Basic Blocks
If the source data terminates before the final basic block is filled, the available source data is mapped to pixels in canonical traversal order until the source is exhausted. All subsequent pixel positions in that basic block are rendered fully transparent. These transparent positions are padding in the rendered representation only; they correspond to no source bits and therefore cannot be interpreted as zero-valued or otherwise present source data.