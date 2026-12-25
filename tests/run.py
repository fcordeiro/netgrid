"""Uso: python tests/run.py [pasta do NetGrid]. Confere o analisador contra contagens conhecidas."""
import json, os, subprocess, sys, tempfile
sys.path.insert(0, os.path.dirname(__file__)); import make_captures as m
exe = os.path.join(sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), '..', 'dist', 'NetGrid'), 'NetGrid.exe'); bad = 0
with tempfile.TemporaryDirectory() as d:
    m.write(d + '/cabo.pcapng', False); m.write(d + '/wifi.pcapng', True)
    for k in ('cabo', 'wifi'):
        rc = subprocess.call([exe, '--analyze', f'{d}/{k}.pcapng', f'{d}/{k}.json', '192.168.0.10'], timeout=60)
        if rc: print(k, 'FALHOU rc', rc); bad += 1; continue
        r = json.load(open(f'{d}/{k}.json', encoding='utf-8'))
        for f, e in m.EXPECT.items(): ok = r[f] == e; bad += not ok; print('ok   ' if ok else 'ERRO ', k, f, r[f], 'esperado', e)
        print('      ', k, 'convertidos', r['Converted'], 'duplicados', r['Duplicates'], 'tcp', r['Tcp'], 'ooo', r['OutOfOrder'], 'dnsmax', r['DnsMax'])
sys.exit(1 if bad else 0)
