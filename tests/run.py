"""Uso: python tests/run.py [pasta do NetGrid]. Confere o analisador contra contagens conhecidas."""
import json, os, subprocess, sys, tempfile
sys.path.insert(0, os.path.dirname(__file__)); import make_captures as m
exe = os.path.join(sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), '..', 'dist', 'NetGrid'), 'NetGrid.exe'); bad = 0
with tempfile.TemporaryDirectory() as d:
    m.write(d + '/cabo.pcapng', False); m.write(d + '/wifi.pcapng', True); m.write(d + '/corte.pcapng', True, 256)
    for k in ('cabo', 'wifi', 'corte'):
        rc = subprocess.call([exe, '--analyze', f'{d}/{k}.pcapng', f'{d}/{k}.json', '192.168.0.10,2001:db8::10', '192.168.0.1'], timeout=60)
        if rc: print(k, 'FALHOU rc', rc); bad += 1; continue
        r = json.load(open(f'{d}/{k}.json', encoding='utf-8'))
        for f, e in m.EXPECT.items(): ok = r[f] == e; bad += not ok; print('ok   ' if ok else 'ERRO ', k, f, r[f], 'esperado', e)
        def chk(n, ok): global bad; bad += not ok; print('ok   ' if ok else 'ERRO ', k, n)
        sv = [x for x in r['Servers'] if x['Ip'] == '198.51.100.7']; chk('servidor lento medido', len(sv) == 1 and sv[0]['Conns'] == 3 and abs(sv[0]['ConnectMs'] - 500) < 5 and abs(sv[0]['ReplyMs'] - 900) < 10)
        fl = {(x['Ip'], x['Port'], x['Refused']): x['Count'] for x in r['Failed']}; chk('conexões que falharam', fl == {('198.51.100.8', 8443, False): 2, ('198.51.100.9', 25, True): 1, ('2001:db8:ffff::5', 443, False): 3})
        chk('só o vaivém de MAC é conflito', [x['Ip'] for x in r['Conflicts']] == ['192.168.0.50'])
        chk('erros de DNS por nome', {(x['Name'], x['Count']) for x in r['DnsErrors']} == {('falha.com', 2), ('nada.com', 1), ('nega.com', 1), ('mudo.com', 3)})
        print('      ', k, 'convertidos', r['Converted'], 'duplicados', r['Duplicates'], 'tcp', r['Tcp'], 'ooo', r['OutOfOrder'], 'dnsmax', r['DnsMax'])
sys.exit(1 if bad else 0)
