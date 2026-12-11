"""Gera app.ico, logo.png e splash.png a partir dos SVG. Correr: python gen.py && python make_assets.py"""
import pathlib, subprocess, sys, tempfile
from PIL import Image, ImageDraw, ImageFont
here = pathlib.Path(__file__).parent; app = here.parent.parent / 'src' / 'Rigwise.App'
tmp = here / '_tmp'; tmp.mkdir(exist_ok=True)  # o Edge nem sempre consegue escrever no %TEMP%
def render(svg):
    out = tmp / (svg + '.png')
    subprocess.run([sys.executable, str(here / 'render.py'), str(here / svg), str(out), '1024'], check=True)
    return Image.open(out).convert('RGBA')
full, small = render('logo.svg'), render('logo-small.svg')
size = lambda im, n: im.resize((n, n), Image.LANCZOS)

frames = [size(small, n) for n in (16, 24, 32, 48)] + [size(full, n) for n in (64, 128, 256)]
frames[-1].save(app / 'app.ico', format='ICO', sizes=[f.size for f in frames], append_images=frames[:-1])
size(full, 256).save(app / 'logo.png')

# splash 380x150, desenhado a 2x
W, H, k = 380, 150, 2
sp = Image.new('RGBA', (W * k, H * k), (0, 0, 0, 0)); d = ImageDraw.Draw(sp)
d.rounded_rectangle((0, 0, W * k - 1, H * k - 1), radius=16 * k, fill=(11, 14, 20, 255), outline=(40, 46, 58, 255), width=2)
sp.alpha_composite(size(full, 64 * k), (84 * k, 34 * k))
font = ImageFont.truetype(r'C:\Windows\Fonts\segoeuib.ttf', 26 * k)
d.text((156 * k, 51 * k), 'Rigwise', font=font, fill=(240, 244, 250, 255))
d.rounded_rectangle((98 * k, 104 * k, 282 * k, 107 * k), radius=2 * k, fill=(40, 120, 255, 255))
sp.resize((W, H), Image.LANCZOS).save(app / 'splash.png')
import shutil; shutil.rmtree(tmp)
print('ok')
