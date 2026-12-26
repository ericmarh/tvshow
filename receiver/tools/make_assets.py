from PIL import Image, ImageDraw, ImageFont, ImageFilter
from pathlib import Path
root = Path(r"D:\APP\AI\apk\tvshow\receiver\res")

def lerp(a,b,t): return int(a+(b-a)*t)
def gradient(size, c1, c2):
    w,h=size; img=Image.new("RGBA",size); px=img.load()
    for y in range(h):
        for x in range(w):
            t=(x/w*0.45+y/h*0.55)
            px[x,y]=(lerp(c1[0],c2[0],t),lerp(c1[1],c2[1],t),lerp(c1[2],c2[2],t),255)
    return img

def icon(size):
    s=size*4
    img=gradient((s,s),(43,224,196,255),(44,125,255,255))
    d=ImageDraw.Draw(img,'RGBA')
    # subtle highlight
    d.ellipse((-s*0.25,-s*0.35,s*1.05,s*0.75), fill=(255,255,255,26))
    # monitor outline
    x0,y0,x1,y1=s*0.20,s*0.26,s*0.80,s*0.68
    r=s*0.075
    d.rounded_rectangle((x0,y0,x1,y1), radius=r, outline=(255,255,255,245), width=int(s*0.055))
    # play triangle
    d.polygon([(s*0.43,s*0.37),(s*0.43,s*0.59),(s*0.64,s*0.48)], fill=(10,30,45,235))
    # stand
    d.line((s*0.5,s*0.68,s*0.5,s*0.79), fill=(255,255,255,235), width=int(s*0.055))
    d.line((s*0.37,s*0.80,s*0.63,s*0.80), fill=(255,255,255,235), width=int(s*0.055))
    # cast arcs at bottom right
    for i,rr in enumerate((s*0.085,s*0.15)):
        cx,cy=s*0.82,s*0.81
        d.arc((cx-rr,cy-rr,cx+rr,cy+rr), 270, 360, fill=(255,255,255,225), width=int(s*0.035))
    # rounded mask
    mask=Image.new('L',(s,s),0); ImageDraw.Draw(mask).rounded_rectangle((0,0,s-1,s-1), radius=int(s*0.23), fill=255)
    img.putalpha(mask)
    return img.resize((size,size),Image.LANCZOS)

for folder,px in [('mipmap-hdpi',72),('mipmap-xhdpi',96),('mipmap-xxhdpi',144),('mipmap-xxxhdpi',192)]:
    p=root/folder; p.mkdir(parents=True,exist_ok=True)
    icon(px).save(p/'ic_launcher.png')

# Android TV banner: 640x360 px for xhdpi (320x180dp)
W,H=1280,720
bg=gradient((W,H),(12,24,43,255),(5,9,18,255))
d=ImageDraw.Draw(bg,'RGBA')
d.ellipse((W*0.55,-H*0.4,W*1.45,H*0.95), fill=(43,224,196,28))
d.ellipse((-W*0.25,H*0.4,W*0.55,H*1.5), fill=(44,125,255,42))
# badge
badge=icon(260)
bg.alpha_composite(badge,(72,226))
fbold=ImageFont.truetype(r"C:\Windows\Fonts\segoeuib.ttf", 122)
ftag=ImageFont.truetype(r"C:\Windows\Fonts\msyhbd.ttc", 44)
fsmall=ImageFont.truetype(r"C:\Windows\Fonts\msyhbd.ttc", 32)
d=ImageDraw.Draw(bg,'RGBA')
d.text((370,220),"TVShow",font=fbold,fill=(244,248,255,255))
d.text((376,362),"局域网 4K60 投屏",font=ftag,fill=(43,224,196,255))
d.text((376,460),"把电脑屏幕与系统声音投到电视",font=fsmall,fill=(152,169,195,255))
# small bottom accent line
d.rounded_rectangle((376,540,1120,546), radius=3, fill=(43,224,196,160))
bg.resize((640,360),Image.LANCZOS).save(root/'drawable-xhdpi'/'tv_banner.png')
print('generated icons and banner')
