import ctypes, os, subprocess, sys, time, statistics, traceback, shutil
ctypes.windll.shcore.SetProcessDpiAwareness(2)
import win32api, win32con, win32gui, win32process, psutil
from PIL import ImageGrab
T=os.environ['RUNNER_TEMP']; OUT='wincheck/out'; os.makedirs(OUT,exist_ok=True)
L=open(OUT+'/log.txt','w')
def say(*a):
    print(*a,flush=True); print(*a,file=L,flush=True)
def env(d,**k): return dict(os.environ,RAMBUTAN_DEMO='1',RAMBUTAN_DATA_DIR=os.path.join(T,d),RAMBUTAN_TOOLS_DIR=os.path.join(T,'tools'),**k)
def exe(v): return os.path.join(T,v,'Rambutan.App.exe')
def startup():
    R={'base':[],'new':[]}
    for i in range(9):
        for v in R:
            t=os.path.join(T,'t.txt')
            if os.path.exists(t): os.remove(t)
            subprocess.run([exe(v)],env=env('s-'+v,RAMBUTAN_STARTUP_TRACE=t,RAMBUTAN_STARTUP_EXIT='1'),timeout=60)
            if i: R[v].append(int(open(t).read()))
    for v in R: say('startup',v,statistics.median(R[v]),R[v])
def wins(pid):
    r=[]
    win32gui.EnumWindows(lambda h,_: r.append(h) if win32gui.IsWindowVisible(h) and win32process.GetWindowThreadProcessId(h)[1]==pid else None,None); return r
def main(pid):
    for _ in range(100):
        w=[h for h in wins(pid) if 'Rambutan' in win32gui.GetWindowText(h)]
        if w: return w[0]
        time.sleep(.2)
    raise Exception('no window')
H=None
def at(x,y):
    a=win32gui.ClientToScreen(H,(0,0)); return a[0]+x,a[1]+y
def move(x,y):
    p=at(x,y); win32api.SetCursorPos(p); win32api.mouse_event(win32con.MOUSEEVENTF_MOVE,1,0); win32api.mouse_event(win32con.MOUSEEVENTF_MOVE,-1,0); time.sleep(.15)
def click(x,y,right=False,wait=.5):
    move(x,y); d,u=(8,16) if right else (2,4); win32api.mouse_event(d,0,0); time.sleep(.05); win32api.mouse_event(u,0,0); time.sleep(wait)
def key(*v,wait=.5):
    for k in v: win32api.keybd_event(k,0)
    for k in reversed(v): win32api.keybd_event(k,0,2)
    time.sleep(wait)
def typ(s):
    for c in s: key(ord(c.upper()),wait=.03)
def shot(n,full=False):
    try: ImageGrab.grab(None if full else win32gui.GetWindowRect(H)).save(f'{OUT}/{n}.png')
    except Exception as e: say('shot',n,e)
def step(n,f):
    try: f(); say('ok',n)
    except Exception: say('FAIL',n,traceback.format_exc())
CTRL,ESC,ENTER=0x11,0x1b,0x0d
def app():
    global H
    say(sys.getwindowsversion(), ImageGrab.grab().size)
    p=subprocess.Popen([exe('new')],env=env('d')); H=main(p.pid); time.sleep(8)
    win32gui.SetWindowPos(H,0,40,20,960,700,0x40); time.sleep(1)
    try: win32gui.SetForegroundWindow(H)
    except Exception as e: say(e)
    def size():
        r=win32gui.GetClientRect(H); say('client',r,'window',win32gui.GetWindowRect(H)); return r[2],r[3]
    w,h=size(); shot('00-screen',True); shot('01-home')
    def caption():
        for n,dx in (('close',22),('max',69),('min',116)): move(w-dx,20); time.sleep(.5); shot('02-hover-'+n)
        move(w-69,20); time.sleep(2.5); shot('02-snap',True); move(300,300)
    step('caption',caption)
    def maximize():
        click(w-69,20,wait=1.2); say('zoomed',win32gui.IsZoomed(H)if hasattr(win32gui,'IsZoomed') else win32gui.GetWindowPlacement(H)[1]); shot('03-max',True)
        W,_=size(); move(W-69,20); time.sleep(.5); shot('03-max-hover'); click(W-69,20,wait=1.2); say('placement',win32gui.GetWindowPlacement(H)[1]); shot('04-restored')
        click(w-116,20,wait=1); say('minimized',win32gui.IsIconic(H)); win32gui.ShowWindow(H,9); time.sleep(1.2); shot('05-after-min')
    step('maximize',maximize)
    def nav():
        click(42,240,wait=.04); shot('06-slide-a'); time.sleep(.06); shot('06-slide-b'); time.sleep(1.5); shot('07-settings')
        key(CTRL,ord('F')); typ('output'); time.sleep(.6); shot('08-filter'); key(ESC)
        key(CTRL,ord('F')); typ('podcasts'); time.sleep(.6); shot('09-podcasts')
    step('nav',nav)
    def menu():
        key(CTRL,ord('K')); typ('daft'); key(ENTER,wait=3); shot('10-search')
        click(500,310,True,wait=.03); shot('11-menu-a',True); time.sleep(.5); shot('11-menu-b',True); key(ESC)
        click(500,310,True,wait=.03); shot('12-menu-again-a',True); time.sleep(.4); shot('12-menu-again-b',True); key(ESC)
        move(206,20); time.sleep(1.5); shot('13-tooltip')
    step('menu',menu)
    def play():
        click(42,156,wait=2); shot('14-library'); click(240,300,wait=3); shot('15-playlist'); click(360,210,wait=4); key(CTRL,ord('P'),wait=3); shot('16-nowplaying')
    step('play',play)
    q=psutil.Process(p.pid); say('memory MB',q.memory_info().rss>>20,'private',q.memory_info().private>>20,'alive',p.poll())
    a=sum(q.cpu_times()[:2]); time.sleep(10); say('cpu % now playing',round((sum(q.cpu_times()[:2])-a)*10,1))
    # Shutting down as the system asks a window to.
    win32gui.PostMessage(H,0x10,0,0); time.sleep(4); say('after close',p.poll(),[win32gui.GetWindowText(x) for x in wins(p.pid)])
    if p.poll() is None: p.kill()
def upgrade():
    # A data folder made by the last release opens in this build.
    global H
    p=subprocess.Popen([exe('base')],env=env('up')); H=main(p.pid); time.sleep(6); click(42,156,wait=2); win32gui.PostMessage(H,0x10,0,0); time.sleep(4)
    if p.poll() is None: p.kill()
    p=subprocess.Popen([exe('new')],env=env('up')); H=main(p.pid); time.sleep(8); shot('20-upgraded'); say('upgraded alive',p.poll()); p.kill()
def hover(v):
    global H
    p=subprocess.Popen([exe(v)],env=env('h-'+v)); H=main(p.pid); time.sleep(12)
    win32gui.SetWindowPos(H,0,40,20,960,700,0x40); time.sleep(2); w=win32gui.GetClientRect(H)[2]
    say(v,'foreground',win32gui.GetForegroundWindow()==H)
    im=ImageGrab.grab
    def look(dx):
        x,y=at(w-dx,20); b=[im((x-9,y-7,x-8,y-6)).getpixel((0,0))]
        move(300,300); time.sleep(.4); b.append(im((x-9,y-7,x-8,y-6)).getpixel((0,0)))
        for k in range(10): win32api.SetCursorPos((x-20+k*2,y)); time.sleep(.03)
        time.sleep(.6); b.append(im((x-9,y-7,x-8,y-6)).getpixel((0,0))); b.append(im((x-9,y-7,x-8,y-6)).getpixel((0,0))); time.sleep(1.5); b.append(im((x-9,y-7,x-8,y-6)).getpixel((0,0))); return b[1:]
    for dx in (116,22,116,22,206,116,22): say(v,dx,look(dx))
    # Now with the window made active by a click on the page's heading.
    click(300,60); say(v,'clicked; foreground',win32gui.GetForegroundWindow()==H)
    for dx in (116,22,69,116,22): say(v,dx,look(dx))
    p.kill()
step('hover new',lambda:hover('new'))
import glob
for f in glob.glob(T+'/*/**/*.log',recursive=True)+glob.glob(T+'/*/**/crash*.json',recursive=True): shutil.copy(f,f'{OUT}/'+os.path.relpath(f,T).replace(os.sep,'_'))
