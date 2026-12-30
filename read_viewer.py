"""Read cached observations from a running local MIDAS API Viewer, without contacting MIDAS."""
import argparse
import json
import os
from pathlib import Path
import sys
import time
import urllib.error
import urllib.parse
import urllib.request


def main():
    p = argparse.ArgumentParser(description="读取本机查看器缓存，默认显示状态。输出 JSON，跟踪模式为每行一页。")
    p.add_argument("view", nargs="?", default="status",
                   choices=["status", "events", "changes", "results", "coverage", "event", "table"])
    p.add_argument("identifier", nargs="?", help="事件编号或表名")
    for name in ("from", "to", "segment", "type", "session", "table", "id"):
        p.add_argument("--" + name, dest=name)
    for name in ("after", "limit", "offset"):
        p.add_argument("--" + name, type=int)
    for name in ("detail", "key", "all", "follow"):
        p.add_argument("--" + name, action="store_true")
    args = p.parse_args()
    params = {k: v for k, v in vars(args).items() if v is not None and k not in
              ("view", "identifier", "all", "follow", "key", "detail")}
    if args.key:
        params["key"] = 1
    if args.detail:
        params["detail"] = 1
    route = args.view
    if route in ("table", "event"):
        if not args.identifier or not all(c.isalnum() or c in "-_" for c in args.identifier):
            p.error("需要表名或事件编号")
        route += "s/" + args.identifier
    elif args.identifier:
        p.error("该查询不接收第二个位置参数")
    if (args.follow or args.all) and args.view not in ("changes", "events", "results"):
        p.error("--all 和 --follow 用于事件列表")
    token_path = Path(os.environ["LOCALAPPDATA"]) / "MidasApiViewer" / "reader-18765.token"
    client = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
    while True:
        try:
            headers = {"X-Viewer-Token": token_path.read_text(encoding="ascii").strip()}
            url = "http://127.0.0.1:18765/viewer/v1/" + route
            if params:
                url += "?" + urllib.parse.urlencode(params)
            req = urllib.request.Request(url, headers=headers, method="GET")
            with client.open(req, timeout=15) as res:
                data = json.load(res)
        except urllib.error.HTTPError as e:
            sys.exit("读取失败 HTTP %d。404 表示对象不存在或未采样，409 表示会话变化或数据尚未核实。" % e.code)
        except (OSError, ValueError):
            sys.exit("本机只读日志不可用。请检查查看器版本、运行用户及本机监听状态。")
        if not args.follow or data.get("events"):
            print(json.dumps(data, ensure_ascii=False), flush=True)
        if not (args.follow or args.all and data.get("more")):
            break
        params.update(after=data["next"], session=data["session"])
        if not data.get("more"):
            time.sleep(1)


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


if __name__ == "__main__":
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")
    main()
