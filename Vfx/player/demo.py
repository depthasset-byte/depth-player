from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw


def create_demo(root):
    root=Path(root)
    w,h=640,360
    x,y=np.meshgrid(np.linspace(0,1,w),np.linspace(0,1,h))
    for variant in ['A','B']:
        folder=root/variant
        folder.mkdir(parents=True,exist_ok=True)
        for n in range(48):
            path=folder/f'shot.{1001+n}.png'
            if path.exists():continue
            wave=.5+.5*np.sin(x*7+y*4+n*.08)
            rgb=np.stack([.04+.16*x,.08+.27*wave,.12+.28*y],-1)
            if variant=='B':rgb=rgb*np.array([1.25,.93,.85])
            image=Image.fromarray(np.uint8(np.clip(rgb,0,1)*255))
            draw=ImageDraw.Draw(image)
            cx=100+n*9
            draw.ellipse((cx-45,140,cx+45,230),fill=(65,210,163) if variant=='A' else (238,171,85))
            draw.rectangle((35,32,605,328),outline=(100,130,150),width=1)
            draw.text((50,48),f'DEPTH PLAYER / SHOT REVIEW     {variant}',fill=(225,235,245))
            draw.text((50,300),f'{1001+n}   |   640 x 360   |   24 fps',fill=(180,205,220))
            image.save(path)
    return root
