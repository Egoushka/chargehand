using System.Text;

namespace Chargehand.Modules.Landing.Engine;

internal static partial class ProofUnits
{
    private sealed class CommentStripper(bool js, bool py, string text)
    {
        private readonly StringBuilder _output = new(text.Length);
        private readonly List<int> _tpl = [];
        private int _i;
        private string? _q;
        private readonly int _n = text.Length;

        public string Run()
        {
            while (_i < _n)
            {
                var c = text[_i];
                if (_q is not null)
                    StepQuoted(c);
                else
                    StepCode(c);
            }
            return _q is not null || _tpl.Count > 0 ? text : _output.ToString();
        }

        private void StepQuoted(char c)
        {
            if (_q!.Length == 3)
            {
                if (At(text, _i, _q))
                {
                    _output.Append(_q);
                    _i += 3;
                    _q = null;
                    return;
                }
                AppendChar(c);
                return;
            }
            if (c == _q[0])
            {
                _q = null;
                AppendChar(c);
                return;
            }
            if (c == '\\' && (_q != "'" || js || py))
            {
                AppendEscape();
                return;
            }
            if (c == '\n' && (js || py) && _q != "`")
            {
                _q = null;
                AppendChar(c);
                return;
            }
            if (js && _q == "`" && At(text, _i, "${"))
            {
                _output.Append("${");
                _i += 2;
                _tpl.Add(0);
                _q = null;
                return;
            }
            AppendChar(c);
        }

        private void StepCode(char c)
        {
            var prev = _i > 0 ? text[_i - 1] : '\n';
            if (StepBackslash(c))
                return;
            if (StepTemplate(c))
                return;
            if (js && c == '/' && StepSlash(c, prev))
                return;
            if (StepHash(c, prev))
                return;
            if (StepQuote(c))
                return;
            AppendChar(c);
        }

        private bool StepBackslash(char c)
        {
            if (c != '\\' || js)
                return false;
            AppendEscape();
            return true;
        }

        private bool StepTemplate(char c)
        {
            if (!js || _tpl.Count == 0 || (c != '{' && c != '}'))
                return false;
            if (c == '{')
                _tpl[^1]++;
            else if (_tpl[^1] == 0)
            {
                _tpl.RemoveAt(_tpl.Count - 1);
                _q = "`";
            }
            else
                _tpl[^1]--;
            AppendChar(c);
            return true;
        }

        private bool StepSlash(char c, char prev)
        {
            if (At(text, _i, "//") || At(text, _i, "/*"))
            {
                if (_i == 0 || " \t\n;{}(),".Contains(prev))
                {
                    StripLineOrBlockComment();
                    return true;
                }
            }
            return StepRegexLiteral();
        }

        private void StripLineOrBlockComment()
        {
            int j;
            if (text[_i + 1] == '/')
            {
                j = text.IndexOf('\n', _i);
                if (j < 0)
                    j = _n;
            }
            else
            {
                j = text.IndexOf("*/", _i + 2, StringComparison.Ordinal);
                j = j < 0 ? _n : j + 2;
            }
            _output.Append(NonNewlineRe.Replace(text[_i..j], " "));
            _i = j;
        }

        private bool StepRegexLiteral()
        {
            var lineStart = _i == 0 ? 0 : text.LastIndexOf('\n', _i - 1) + 1;
            var before = text[lineStart.._i].TrimEnd();
            var end = CanStartRegex(before) ? RegexEnd(_i + 1) : -1;
            if (end < 0)
                return false;
            _output.Append(text.AsSpan(_i, end + 1 - _i));
            _i = end + 1;
            return true;
        }

        private static bool CanStartRegex(string before) =>
            before.Length == 0 || "=(,:[!&|?{};+-*%<>~^".Contains(before[^1]) || before.EndsWith("return", StringComparison.Ordinal);

        private int RegexEnd(int start)
        {
            var j = start;
            var cls = false;
            while (j < _n && text[j] != '\n')
            {
                if (text[j] == '\\')
                {
                    j += 2;
                    continue;
                }
                if (text[j] == '[')
                    cls = true;
                else if (text[j] == ']')
                    cls = false;
                else if (text[j] == '/' && !cls)
                    return j;
                j++;
            }
            return -1;
        }

        private bool StepHash(char c, char prev)
        {
            if (js || c != '#' || !HashStartsComment(prev))
                return false;
            var j = text.IndexOf('\n', _i);
            if (j < 0)
                j = _n;
            _output.Append(' ', j - _i);
            _i = j;
            return true;
        }

        private bool HashStartsComment(char prev) =>
            (py || " \t\n;|&(".Contains(prev)) && !(prev == ' ' && _i > 1 && text[_i - 2] == '\\');

        private bool StepQuote(char c)
        {
            if (!(c is '\'' or '"' or '`') || (c == '`' && !js))
                return false;
            _q = py && At(text, _i, new string(c, 3)) ? new string(c, 3) : c.ToString();
            _output.Append(_q);
            _i += _q.Length;
            return true;
        }

        private void AppendChar(char c)
        {
            _output.Append(c);
            _i++;
        }

        private void AppendEscape()
        {
            _output.Append(text.AsSpan(_i, Math.Min(2, _n - _i)));
            _i += 2;
        }
    }

}
