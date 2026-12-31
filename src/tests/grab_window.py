"""PrintWindow 抓启动器窗口 + 可选点击顶栏。用法: grab_window.py [开始|Mod|游戏本体|设置] out.png"""
import ctypes, sys, time
from ctypes import wintypes
from PIL import Image
u=ctypes.windll.user32
u.SetProcessDPIAware()
class R(ctypes.Structure):
    _fields_=[('l',ctypes.c_long),('t',ctypes.c_long),('r',ctypes.c_long),('b',ctypes.c_long)]
def find():
    out=[]
    P=ctypes.WINFUNCTYPE(wintypes.BOOL,wintypes.HWND,wintypes.LPARAM)
    def cb(h,_):
        n=u.GetWindowTextLengthW(h)
        if n:
            b=ctypes.create_unicode_buffer(n+1); u.GetWindowTextW(h,b,n+1)
            if 'StS2' in b.value and u.IsWindowVisible(h):
                rc=R(); u.GetWindowRect(h,ctypes.byref(rc))
                out.append(((rc.r-rc.l)*(rc.b-rc.t),h))
        return True
    u.EnumWindows(P(cb),0)
    out.sort(reverse=True)
    return out[0][1] if out else None
def grab(hw,path):
    rc=R(); u.GetWindowRect(hw,ctypes.byref(rc))
    w,h=rc.r-rc.l, rc.b-rc.t
    hdc=u.GetWindowDC(hw); g=ctypes.windll.gdi32
    mem=g.CreateCompatibleDC(hdc); bmp=g.CreateCompatibleBitmap(hdc,w,h); g.SelectObject(mem,bmp)
    u.PrintWindow(hw,mem,2)
    class BMI(ctypes.Structure):
        _fields_=[('biSize',ctypes.c_uint32),('biWidth',ctypes.c_int32),('biHeight',ctypes.c_int32),
                  ('biPlanes',ctypes.c_uint16),('biBitCount',ctypes.c_uint16),('biCompression',ctypes.c_uint32),
                  ('biSizeImage',ctypes.c_uint32),('biXPelsPerMeter',ctypes.c_int32),('biYPelsPerMeter',ctypes.c_int32),
                  ('biClrUsed',ctypes.c_uint32),('biClrImportant',ctypes.c_uint32)]
    bmi=BMI(); bmi.biSize=ctypes.sizeof(BMI); bmi.biWidth=w; bmi.biHeight=-h; bmi.biPlanes=1; bmi.biBitCount=32
    buf=ctypes.create_string_buffer(w*h*4)
    g.GetDIBits(mem,bmp,0,h,buf,ctypes.byref(bmi),0)
    Image.frombuffer('RGBA',(w,h),buf.raw,'raw','BGRA',0,1).convert('RGB').save(path)
    print("saved",path,w,h)
def click_abs(x,y):
    u.SetCursorPos(int(x),int(y)); time.sleep(0.2)
    u.mouse_event(0x0002,0,0,0,0); time.sleep(0.06); u.mouse_event(0x0004,0,0,0,0); time.sleep(0.9)
if __name__=='__main__':
    hw=find()
    if not hw: raise SystemExit("no launcher window")
    rc=R(); u.GetWindowRect(hw,ctypes.byref(rc))
    tabs={'开始':72,'Mod':182,'游戏本体':292,'设置':404}
    if len(sys.argv)>2 and sys.argv[1] in tabs:
        click_abs(rc.l+tabs[sys.argv[1]], rc.t+84)
    grab(hw, sys.argv[-1])
