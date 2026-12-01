"""Minimal YAML parser for harness.yaml configuration.

Safe subset: top-level mappings, string/number/boolean values, lists.
Not a full YAML implementation; used by harness.py and task.py.
"""

import re


class HYamlError(Exception):
    """YAML parsing error."""
    pass


def loads(text):
    """Parse YAML text into Python dict/list/value."""
    lines = text.strip().split('\n')
    return _parse_lines(lines, 0, 0)[0]


def dumps(obj, indent=0):
    """Serialize Python dict/list/value into YAML text."""
    if isinstance(obj, dict):
        if not obj:
            return '{}'
        lines = []
        for k, v in obj.items():
            if isinstance(v, (dict, list)) and v:
                lines.append(' ' * indent + f'{k}:')
                lines.append(dumps(v, indent + 2))
            elif isinstance(v, str) and ('\n' in v or ':' in v or v.startswith('"')):
                lines.append(' ' * indent + f'{k}: {_quote_str(v)}')
            else:
                val = dumps(v, 0)
                lines.append(' ' * indent + f'{k}: {val}')
        return '\n'.join(lines)
    elif isinstance(obj, list):
        if not obj:
            return '[]'
        lines = []
        for item in obj:
            val = dumps(item, indent + 2)
            lines.append(' ' * indent + f'- {val}' if '\n' not in val else ' ' * indent + '-\n' + val)
        return '\n'.join(lines)
    elif isinstance(obj, bool):
        return 'true' if obj else 'false'
    elif isinstance(obj, (int, float)):
        return str(obj)
    elif obj is None:
        return 'null'
    else:
        return _quote_str(str(obj))


def _quote_str(s):
    """Quote a string if needed."""
    if not s or re.search(r'[:\[\]{},&*#?|<>=!%@`\n]', s) or s[0] in ('-', '?', ':'):
        return '"' + s.replace('\\', '\\\\').replace('"', '\\"') + '"'
    return s


def _parse_lines(lines, start, base_indent):
    """Parse YAML lines; return (object, next_line_index)."""
    i = start
    result = {}
    current_key = None
    current_list = None

    while i < len(lines):
        line = lines[i]
        stripped = line.lstrip()
        if not stripped or stripped.startswith('#'):
            i += 1
            continue

        indent = len(line) - len(stripped)
        if indent < base_indent:
            return (result if result else current_list, i)

        if indent > base_indent and current_key is None:
            raise HYamlError(f"line {i + 1}: unexpected indent {indent} (expected {base_indent})")

        if stripped.startswith('- '):
            if current_list is None:
                current_list = []
            value_str = stripped[2:].strip()
            if re.match(r'^[A-Za-z_][\w.-]*:(\s|$)', value_str):
                # list item that is a mapping: "- key: v" plus deeper-indented siblings
                block = [' ' * (indent + 2) + value_str]
                j = i + 1
                while j < len(lines):
                    nxt = lines[j]
                    if nxt.strip() and (len(nxt) - len(nxt.lstrip())) <= indent:
                        break
                    block.append(nxt)
                    j += 1
                item = _parse_lines(block, 0, indent + 2)[0]
                current_list.append(item if item is not None else {})
                i = j
            elif value_str and not value_str.startswith('{'):
                current_list.append(_parse_scalar(value_str))
                i += 1
            else:
                i += 1
        elif ': ' in stripped or ':' == stripped[-1]:
            colon_idx = stripped.find(':')
            key = stripped[:colon_idx].strip()
            value_str = stripped[colon_idx + 1:].strip()

            if not key:
                raise HYamlError(f"line {i + 1}: empty key")

            if not value_str or value_str == '[]' or value_str == '{}':
                val, next_i = _parse_lines(lines, i + 1, base_indent + 2)
                if val is None:
                    result[key] = [] if value_str == '[]' else ({} if value_str == '{}' else None)
                else:
                    result[key] = val
                i = next_i
            else:
                result[key] = _parse_scalar(value_str)
                i += 1
            current_key = key
        else:
            i += 1

    return (result if result else current_list, i)


def _parse_scalar(value_str):
    """Parse a scalar value."""
    value_str = value_str.strip()
    if not value_str:
        return None
    if value_str in ('true', 'True', 'yes'):
        return True
    if value_str in ('false', 'False', 'no'):
        return False
    if value_str == 'null':
        return None
    if value_str[0] == '"' and value_str[-1] == '"':
        return value_str[1:-1].replace('\\"', '"').replace('\\\\', '\\')
    if value_str[0] == "'" and value_str[-1] == "'":
        return value_str[1:-1].replace("''", "'")
    try:
        if '.' in value_str:
            return float(value_str)
        return int(value_str)
    except ValueError:
        return value_str
