"""Prototype of PATHWAY_NEXT 2.6's register extractor, to measure coverage before the contract is fixed.

Rules (left to right, first match wins at each position):
  J  '{' or '[' starting a balanced span that parses as a JSON object or array (strings tracked while balancing)
  Q  '"' ... next '"'  (no escapes; an unclosed quote ends extraction)
  N  a number -?[0-9]+(.[0-9]+)? that is canonical, standalone (whitespace, start or ',' before; whitespace, end
     or one of , . ; : ? ! after) and not in an arithmetic run (an operator + - * / ^ % ( ) on either side, with a digit,
     operator or bracket past it)
  P  (optional) a dotted path: a whitespace-delimited word [A-Za-z_][A-Za-z0-9_]*(.[A-Za-z_][A-Za-z0-9_]*)+
     after trailing . , ; : ? ! are stripped
"""
import json, re, sys, collections
from decimal import Decimal

OPS = set('+-*/^%()')
NUM = re.compile(r'-?[0-9]+(?:\.[0-9]+)?')
PATH = re.compile(r'[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)+')


def balanced(s, i):
    depth, ins, j = 0, False, i
    while j < len(s):
        c = s[j]
        if ins:
            if c == '\\': j += 1
            elif c == '"': ins = False
        elif c == '"': ins = True
        elif c in '{[': depth += 1
        elif c in '}]':
            depth -= 1
            if depth == 0: return j + 1
        j += 1
    return None


def canonical(t):
    """The text JsonValues.Number would write back: no leading zeros, no trailing fractional zeros, no -0."""
    if re.match(r'-?0[0-9]', t) or t in ('-0',) or re.fullmatch(r'-?0\.0+', t): return False
    return not ('.' in t and t.endswith('0'))


def neighbour(s, i, step):
    while 0 <= i < len(s) and s[i] == ' ': i += step
    return s[i] if 0 <= i < len(s) else None


def arithmetic(s, i, step):
    """The nearest non-space character is an operator, and the nearest past it is a digit, operator or bracket."""
    while 0 <= i < len(s) and s[i] == ' ': i += step
    if not (0 <= i < len(s)) or s[i] not in OPS: return False
    k = i + step
    while 0 <= k < len(s) and s[k] == ' ': k += step
    return 0 <= k < len(s) and (s[k].isdigit() or s[k] in OPS)


def extract(s, paths=False, limit=16):
    regs, i = [], 0
    while i < len(s) and len(regs) < limit:
        c = s[i]
        if c in '{[':
            end = balanced(s, i)
            if end:
                try:
                    v = json.loads(s[i:end])
                    if isinstance(v, (dict, list)):
                        regs.append(('object' if isinstance(v, dict) else 'array', i, end, s[i:end])); i = end; continue
                except ValueError: pass
        if c == '"':
            end = s.find('"', i + 1)
            if end < 0: break
            regs.append(('string', i, end + 1, s[i + 1:end])); i = end + 1; continue
        if (c.isdigit() or (c == '-' and i + 1 < len(s) and s[i + 1].isdigit())) and (i == 0 or s[i - 1] in ' ,'):
            m = NUM.match(s, i)
            end = m.end()
            after_ok = end == len(s) or s[end] in ' ,.;:?!' and not (s[end] == '.' and end + 1 < len(s) and s[end + 1].isdigit())
            if after_ok and canonical(m.group()) and not arithmetic(s, i - 1, -1) and not arithmetic(s, end, 1):
                regs.append(('number', i, end, m.group())); i = end; continue
            i = end; continue
        if paths and (i == 0 or s[i - 1] == ' ') and (c.isalpha() or c == '_'):
            w = i
            while w < len(s) and s[w] != ' ': w += 1
            word = s[i:w].rstrip('.,;:?!')
            if PATH.fullmatch(word):
                regs.append(('path', i, i + len(word), word)); i += len(word); continue
            i = w; continue
        i += 1
    return regs


def view(s, regs):
    out, at = [], 0
    for n, (_, a, b, _) in enumerate(regs):
        out.append(s[at:a].replace('$', '$$')); out.append(f'${n}'); at = b
    out.append(s[at:].replace('$', '$$'))
    return ''.join(out)


if __name__ == '__main__':
    path = sys.argv[1]; paths = '--paths' in sys.argv
    LIST = {'parts', 'numbers'}
    TRANSFORM = {'sep', 'sep2'}
    VERBATIM_FREE = {'expr'}
    per_slot = collections.Counter(); per_slot_cov = collections.Counter()
    req_all = req_copy_left = req_transform_only = 0
    spurious = collections.Counter(); spurious_ex = collections.defaultdict(list)
    dollar = overflow = 0; nregs = collections.Counter(); cats = collections.Counter()
    for line in open(path):
        e = json.loads(line)
        s = e['request']; regs = extract(s, paths)
        cats[e['category']] += 1
        nregs[len(regs)] += 1
        if '$' in s: dollar += 1
        if len(extract(s, paths, 10**6)) > 16: overflow += 1
        spans = {(a, b) for (_, a, b, _) in regs}
        used = set()
        if e['category'] != 'P':
            for r in regs:
                spurious[(e['category'], r[0])] += 1
                if len(spurious_ex[(e['category'], r[0])]) < 3: spurious_ex[(e['category'], r[0])].append(r[3])
            continue
        left_copy = left_transform = False
        for v in e['values']:
            slot, a, b = v['slot'], v['start'], v['start'] + v['length']
            per_slot[slot] += 1
            if slot in TRANSFORM:
                left_transform = True; continue
            if slot in LIST:
                items = [(r[1], r[2]) for r in regs if a <= r[1] and r[2] <= b]
                n_items = len(re.split(r', | and ', v['text']))
                ok = len(items) == n_items
                used |= set(items)
            else:
                ok = (a, b) in spans
                if ok: used.add((a, b))
            if ok: per_slot_cov[slot] += 1
            else: left_copy = True
        for r in regs:
            if (r[1], r[2]) not in used:
                spurious[('P', r[0])] += 1
                if len(spurious_ex[('P', r[0])]) < 3: spurious_ex[('P', r[0])].append((r[3], s))
        if not left_copy and not left_transform: req_all += 1
        elif not left_copy: req_transform_only += 1
        else: req_copy_left += 1
    print(json.dumps({'categories': cats, 'paths': paths,
                      'P_requests': {'every_literal_a_register': req_all, 'only_closed_set_transforms_left': req_transform_only,
                                     'a_free_copy_left': req_copy_left},
                      'slots': {k: f'{per_slot_cov[k]}/{per_slot[k]}' for k in per_slot},
                      'registers_per_request': dict(sorted(nregs.items())),
                      'requests_with_dollar': dollar, 'requests_over_16': overflow,
                      'spurious': {f'{c}/{t}': n for (c, t), n in spurious.items()},
                      'spurious_examples': {f'{c}/{t}': x for (c, t), x in spurious_ex.items()}}, indent=1, default=str))
