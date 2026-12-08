import json
import sys
import time
from pathlib import Path

from PySide6.QtCore import QStandardPaths, QTimer
from PySide6.QtWidgets import QApplication
from player import gl
from player.host import HostSession
from player.window import PlayerWindow


def main():
    gl.configure()
    app=QApplication(sys.argv)
    app.setApplicationName('Depth Player')
    app.setOrganizationName('Depth')
    args = sys.argv[1:]
    hosted = len(args) >= 2 and args[0] == '--host-session'
    resident = hosted and '--resident' in args[2:]
    if resident:
        app.setQuitOnLastWindowClosed(False)
    def report_error(kind,value,tb):
        import traceback
        from PySide6.QtWidgets import QMessageBox
        folder=Path(QStandardPaths.writableLocation(QStandardPaths.StandardLocation.AppLocalDataLocation))
        message=''.join(traceback.format_exception(kind,value,tb))
        try:
            folder.mkdir(parents=True, exist_ok=True)
            with (folder/'runtime-errors.log').open('a',encoding='utf-8') as f:f.write(message+'\n')
        except OSError:pass
        if hosted:
            app.exit(1)
        else:
            QMessageBox.warning(None,'뎁스플레이어 오류',str(value))
    sys.excepthook=report_error
    try:
        session = HostSession(args[1], resident=resident) if hosted else None
        window = PlayerWindow(host_session=session)
    except Exception:
        if not hosted:
            raise
        report_error(*sys.exc_info())
        return 1
    if not resident:
        window.show()
    if session:
        QTimer.singleShot(0, lambda: session.start(window))
    elif '--verify' in args:
        output=Path(args[args.index('--verify')+1])
        output.mkdir(parents=True,exist_ok=True)
        began=time.monotonic()
        index = args.index('--verify') + 2
        if index == len(args):
            window.open_demo()
        else:
            window.add_files(args[index:], report_errors=False)
        timer=QTimer(window)
        def verify():
            if window.busy and time.monotonic()-began<30:return
            error=getattr(window,'last_error',None)
            result={'executable':sys.executable,'frozen':bool(getattr(sys,'frozen',False)),'layers':len(window.layers),'frame':window.frame,'rendered':window.last_display is not None,'error':error,'engine':'GPU' if window.last_gpu else 'CPU','gpu_error':window.gpu_error,'gpu':window.last_gpu['renderer'] if window.last_gpu else None}
            window.grab().save(str(output/'native-ui.png'))
            (output/'native-result.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
            timer.stop();window.dirty=False
            app.exit(1 if error or not result['rendered'] else 0)
        timer.timeout.connect(verify);timer.start(100)
    elif '--demo' in args:window.open_demo()
    elif args:
        if args[0].endswith('.depth.json'):window.load_project(args[0])
        else:window.add_files(args)
    return app.exec()


if __name__=='__main__':
    sys.exit(main())
