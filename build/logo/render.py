"""Renderiza um SVG para PNG transparente com o Edge headless. Uso: python render.py in.svg out.png tamanho"""
import subprocess, sys, pathlib, tempfile
src, out, size = pathlib.Path(sys.argv[1]).resolve(), pathlib.Path(sys.argv[2]).resolve(), int(sys.argv[3])
html = pathlib.Path(tempfile.mkdtemp()) / 'r.html'
html.write_text(f'<html><body style="margin:0;background:transparent"><img src="{src.as_uri()}" width="{size}" height="{size}" style="display:block"></body></html>')
edge = r'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
subprocess.run([edge, '--headless=new', f'--user-data-dir={html.parent}', '--disable-gpu', '--hide-scrollbars', '--allow-file-access-from-files',
                f'--screenshot={out}', f'--window-size={size},{size}', '--default-background-color=00000000', html.as_uri()],
               check=True, capture_output=True, timeout=60)
import time  # o msedge.exe pode sair antes de o processo filho gravar o PNG
for _ in range(100):
    if out.exists() and out.stat().st_size: break
    time.sleep(0.2)
else:
    sys.exit(f'Edge não gerou {out}')
time.sleep(0.3)
