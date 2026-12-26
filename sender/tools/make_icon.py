from PIL import Image
src=Image.open(r"D:\APP\AI\apk\tvshow\receiver\res\mipmap-xxxhdpi\ic_launcher.png").convert("RGBA")
src.save(r"D:\APP\AI\apk\tvshow\sender\TvShow.Sender\Assets\app.ico", format="ICO", sizes=[(256,256),(128,128),(64,64),(48,48),(32,32),(16,16)])
print("app.ico written")
