"""Gera logo.svg e logo-small.svg (Rigwise). Correr: python gen.py"""
import math
C = 512

def pt(r, deg):
    a = math.radians(deg)
    return C + r * math.cos(a), C + r * math.sin(a)

def ring(r, w, start, end, head_w, head_len):
    x1, y1 = pt(r, start); x2, y2 = pt(r, end)
    a = math.radians(end)
    tx, ty = -math.sin(a), math.cos(a)      # tangente (sentido horário)
    nx, ny = math.cos(a), math.sin(a)       # radial
    b1 = (x2 + head_w * nx, y2 + head_w * ny); b2 = (x2 - head_w * nx, y2 - head_w * ny)
    tip = (x2 + head_len * tx, y2 + head_len * ty)
    arc = f'<path d="M{x1:.1f} {y1:.1f} A{r} {r} 0 1 1 {x2:.1f} {y2:.1f}" fill="none" stroke="url(#ring)" stroke-width="{w}" stroke-linecap="round"/>'
    head = (f'<path d="M{b1[0]:.1f} {b1[1]:.1f} L{tip[0]:.1f} {tip[1]:.1f} L{b2[0]:.1f} {b2[1]:.1f} Z" '
            f'fill="url(#ring)" stroke="url(#ring)" stroke-width="{w*0.35:.0f}" stroke-linejoin="round"/>')
    return arc + head

BOLT = "590,262 330,550 505,550 440,762 694,468 522,468"

def svg(small):
    m = 40 if small else 96           # margem do quadrado
    rx = 200 if small else 190
    defs = f'''<defs>
  <linearGradient id="bg" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#1A2945"/><stop offset="1" stop-color="#0B1322"/></linearGradient>
  <linearGradient id="ring" gradientUnits="userSpaceOnUse" x1="820" y1="180" x2="220" y2="860"><stop offset="0" stop-color="#4FD6FF"/><stop offset="0.55" stop-color="#2878FF"/><stop offset="1" stop-color="#1F5BE6"/></linearGradient>
  <linearGradient id="bolt" x1="0.6" y1="0" x2="0.3" y2="1"><stop offset="0" stop-color="#8BEBFF"/><stop offset="0.5" stop-color="#3C9BFF"/><stop offset="1" stop-color="#2068F0"/></linearGradient>
  <linearGradient id="boltsm" x1="0.6" y1="0" x2="0.3" y2="1"><stop offset="0" stop-color="#C8F6FF"/><stop offset="1" stop-color="#5AB4FF"/></linearGradient>
  <linearGradient id="seam" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#FFD27A"/><stop offset="1" stop-color="#FF8A3D"/></linearGradient>
  <filter id="glow" x="-50%" y="-50%" width="200%" height="200%"><feGaussianBlur stdDeviation="22"/></filter>
</defs>'''
    s = [f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1024 1024">', defs,
         f'<rect x="{m}" y="{m}" width="{1024-2*m}" height="{1024-2*m}" rx="{rx}" fill="url(#bg)"/>']
    if small:
        s.append(ring(330, 64, -21, 296, 78, 110))
        s.append(f'<polygon points="{BOLT}" fill="url(#boltsm)" transform="translate(512 512) scale(1.12) translate(-512 -512)"/>')
    else:
        s.append(f'<rect x="{m+18}" y="{m+18}" width="{1024-2*m-36}" height="{1024-2*m-36}" rx="{rx-18}" fill="none" stroke="#5B7BA6" stroke-opacity="0.35" stroke-width="4"/>')
        s.append(f'<circle cx="{C}" cy="{C}" r="228" fill="none" stroke="#2A3F62" stroke-width="4"/>')
        for i in range(48):
            d = i * 7.5
            if 285 < d % 360 < 330:          # sem marcas por baixo da ponta da seta
                continue
            major = i % 12 == 0
            r1, r2 = (238, 272) if major else (250, 266)
            x1, y1 = pt(r1, d); x2, y2 = pt(r2, d)
            s.append(f'<line x1="{x1:.1f}" y1="{y1:.1f}" x2="{x2:.1f}" y2="{y2:.1f}" stroke="#6F93C4" stroke-opacity="{0.9 if major else 0.55}" stroke-width="{9 if major else 6}" stroke-linecap="round"/>')
        s.append('<g filter="url(#glow)" opacity="0.55">' + ring(310, 34, -21, 300, 60, 95) + '</g>')
        s.append(ring(310, 34, -21, 300, 60, 95))
        s.append(f'<polygon points="{BOLT}" fill="#2E8BFF" filter="url(#glow)" opacity="0.8"/>')
        s.append(f'<polygon points="{BOLT}" fill="url(#bolt)" stroke="#BFF3FF" stroke-opacity="0.5" stroke-width="5" stroke-linejoin="round"/>')
        # metade direita mais escura: dá volume
        s.append('<polygon points="590,262 472,512 560,502 440,762 694,468 522,468" fill="#0B3A9E" opacity="0.30"/>')
        s.append('<polyline points="568,318 472,512 560,502 456,712" fill="none" stroke="url(#seam)" stroke-width="8" stroke-opacity="0.9" stroke-linejoin="round" stroke-linecap="round"/>')
    s.append('</svg>')
    return '\n'.join(s)

open('logo.svg', 'w').write(svg(False))
open('logo-small.svg', 'w').write(svg(True))
