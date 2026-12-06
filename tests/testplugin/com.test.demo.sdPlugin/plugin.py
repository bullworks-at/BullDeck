#!/usr/bin/env python3
# Test-Plugin im Stream-Deck-Protokoll (für die BullDeck-Tests)
import sys, json, base64, os
from websockets.sync.client import connect
a = sys.argv
port = a[a.index('-port') + 1]; uuid = a[a.index('-pluginUUID') + 1]
reg = a[a.index('-registerEvent') + 1]; info = json.loads(a[a.index('-info') + 1])
log = open(os.path.join(os.path.dirname(__file__), 'events.log'), 'a', buffering=1)
png = base64.b64encode(open(os.path.join(os.path.dirname(__file__), 'imgs', 'counter.png'), 'rb').read()).decode()
svg = '<svg xmlns="http://www.w3.org/2000/svg" width="72" height="72"><rect width="72" height="72" fill="red"/></svg>'
with connect(f'ws://127.0.0.1:{port}') as ws:
    ws.send(json.dumps({'event': reg, 'uuid': uuid}))
    log.write(f'info {info["plugin"]["uuid"]} {info["devices"][0]["size"]["columns"]}x{info["devices"][0]["size"]["rows"]}\n')
    counts = {}
    for raw in ws:
        m = json.loads(raw); ev = m.get('event'); ctx = m.get('context')
        log.write(f'{ev} {m.get("action","")} {json.dumps(m.get("payload",{}).get("settings",{}))}\n')
        if ev == 'willAppear' and m['action'] == 'com.test.demo.counter':
            counts[ctx] = m['payload']['settings'].get('count', 0)
            ws.send(json.dumps({'event': 'setTitle', 'context': ctx, 'payload': {'title': f'#{counts[ctx]}', 'target': 0}}))
            ws.send(json.dumps({'event': 'setImage', 'context': ctx, 'payload': {'image': 'data:image/png;base64,' + png, 'target': 0}}))
        elif ev == 'willAppear' and m['action'] == 'com.test.demo.svg':
            ws.send(json.dumps({'event': 'setImage', 'context': ctx, 'payload': {'image': 'data:image/svg+xml;charset=utf8,' + svg}}))
        elif ev == 'keyDown' and m['action'] == 'com.test.demo.counter':
            counts[ctx] = counts.get(ctx, 0) + 1
            ws.send(json.dumps({'event': 'setSettings', 'context': ctx, 'payload': {'count': counts[ctx]}}))
            ws.send(json.dumps({'event': 'setTitle', 'context': ctx, 'payload': {'title': f'#{counts[ctx]}'}}))
            ws.send(json.dumps({'event': 'showOk', 'context': ctx}))
        elif ev == 'sendToPlugin':
            ws.send(json.dumps({'event': 'sendToPropertyInspector', 'context': ctx, 'payload': {'echo': m['payload']}}))
        elif ev == 'didReceiveSettings':
            counts[ctx] = m['payload']['settings'].get('count', counts.get(ctx, 0))
