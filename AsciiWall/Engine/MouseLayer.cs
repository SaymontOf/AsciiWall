using AsciiWall.Rendering;

namespace AsciiWall.Engine;

internal enum MouseMode { Off, Glow, Ripples, Lens }

/// <summary>
/// Pós-processamento aplicado sobre a grade depois que o efeito desenhou:
/// lanterna, ondas ou lupa seguindo o cursor. Um por monitor.
/// </summary>
internal sealed class MouseLayer
{
    private const string Noise = "01!@#$%&*+=?/\\|<>~^:;ABCDEFXYZ";
    private const float IdleFadeSeconds = 2.5f;
    private const float RippleLife = 1.4f;
    private const int MaxRipples = 24;

    private struct Ripple
    {
        public float X, Y, Born, Strength;
    }

    private readonly List<Ripple> _ripples = [];
    private char[] _snapChars = [];
    private uint[] _snapColors = [];
    private float _sx, _sy;          // posição suavizada (pixels relativos ao monitor)
    private float _rawX, _rawY;      // última posição real
    private float _emitX, _emitY;    // onde a última onda de movimento nasceu
    private bool _hasPosition;
    private float _presence;         // 0..1, some suavemente quando o mouse para ou sai do desktop
    private double _lastMove = double.NegativeInfinity;
    private uint _seed = 0x2545F491;

    public static MouseMode Parse(string? mode) => mode switch
    {
        "glow" => MouseMode.Glow,
        "ripples" => MouseMode.Ripples,
        "lens" => MouseMode.Lens,
        _ => MouseMode.Off,
    };

    public void Apply(AsciiCanvas canvas, MouseInput input, Rectangle bounds, Size cell,
                      MouseMode mode, float radiusCells, uint accent, float dt)
    {
        if (mode == MouseMode.Off)
        {
            _ripples.Clear();
            _presence = 0;
            return;
        }

        float t = (float)input.Time;
        float px = input.Screen.X - bounds.X;
        float py = input.Screen.Y - bounds.Y;
        bool inside = bounds.Contains(input.Screen);
        bool active = inside && input.OverDesktop;
        float radius = radiusCells * cell.Width; // em pixels, para o círculo ficar redondo

        UpdateTracking(px, py, inside, input.Time, dt);

        // Presença: acende com o mouse em movimento sobre o desktop, apaga devagar quando ele para.
        bool wantVisible = active && input.Time - _lastMove < IdleFadeSeconds;
        float target = wantVisible ? 1f : 0f;
        _presence += (target - _presence) * Math.Min(1f, dt * (wantVisible ? 6f : 1.5f));

        // Ondas: clique (qualquer modo) e rastro de movimento (modo Ondas).
        if (active && input.Clicked) AddRipple(px, py, t, 1f);
        if (active && mode == MouseMode.Ripples)
        {
            float moved = Distance(px, py, _emitX, _emitY);
            if (moved > cell.Width * 3)
            {
                AddRipple(px, py, t, Math.Clamp(moved / (cell.Width * 10), 0.4f, 0.8f));
                _emitX = px;
                _emitY = py;
            }
        }
        _ripples.RemoveAll(r => t - r.Born > RippleLife);

        bool cursorLayer = mode is MouseMode.Glow or MouseMode.Lens && _presence > 0.01f;
        if (!cursorLayer && _ripples.Count == 0) return;

        if (!TryGetAffectedBox(canvas, cell, radius, t, cursorLayer, out int x0, out int y0, out int x1, out int y1))
            return;

        Snapshot(canvas);
        Render(canvas, cell, mode, radius, accent, t, cursorLayer, x0, y0, x1, y1);
    }

    private void UpdateTracking(float px, float py, bool inside, double time, float dt)
    {
        if (!_hasPosition)
        {
            _sx = _rawX = _emitX = px;
            _sy = _rawY = _emitY = py;
            _hasPosition = true;
        }
        if (inside && Distance(px, py, _rawX, _rawY) > 0.5f) _lastMove = time;
        _rawX = px;
        _rawY = py;

        // Segue o cursor com um leve atraso: o movimento fica "líquido" em vez de travado na grade.
        float k = Math.Min(1f, dt * 18f);
        _sx += (px - _sx) * k;
        _sy += (py - _sy) * k;
    }

    private void AddRipple(float x, float y, float t, float strength)
    {
        if (_ripples.Count >= MaxRipples) _ripples.RemoveAt(0);
        _ripples.Add(new Ripple { X = x, Y = y, Born = t, Strength = strength });
    }

    private static float RippleRadius(float age, float radius) => age * radius * 2.6f;

    /// <summary>Retângulo de células que pode ser afetado neste quadro (evita varrer a tela inteira).</summary>
    private bool TryGetAffectedBox(AsciiCanvas canvas, Size cell, float radius, float t, bool cursorLayer,
                                   out int x0, out int y0, out int x1, out int y1)
    {
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        void Include(float cx, float cy, float r)
        {
            minX = Math.Min(minX, cx - r); maxX = Math.Max(maxX, cx + r);
            minY = Math.Min(minY, cy - r); maxY = Math.Max(maxY, cy + r);
        }

        if (cursorLayer) Include(_sx, _sy, radius * 1.1f);
        foreach (var r in _ripples)
            Include(r.X, r.Y, RippleRadius(t - r.Born, radius) + radius * 0.6f);

        x0 = Math.Max(0, (int)(minX / cell.Width) - 1);
        y0 = Math.Max(0, (int)(minY / cell.Height) - 1);
        x1 = Math.Min(canvas.Cols - 1, (int)(maxX / cell.Width) + 1);
        y1 = Math.Min(canvas.Rows - 1, (int)(maxY / cell.Height) + 1);
        return x0 <= x1 && y0 <= y1;
    }

    private void Snapshot(AsciiCanvas canvas)
    {
        int n = canvas.Chars.Length;
        if (_snapChars.Length != n)
        {
            _snapChars = new char[n];
            _snapColors = new uint[n];
        }
        Array.Copy(canvas.Chars, _snapChars, n);
        Array.Copy(canvas.Colors, _snapColors, n);
    }

    private void Render(AsciiCanvas canvas, Size cell, MouseMode mode, float radius, uint accent, float t,
                        bool cursorLayer, int x0, int y0, int x1, int y1)
    {
        int cols = canvas.Cols, rows = canvas.Rows;
        float cw = cell.Width, ch = cell.Height;
        float rippleWidth = Math.Max(cw * 2f, radius * 0.22f);

        for (int y = y0; y <= y1; y++)
        {
            float cy = (y + 0.5f) * ch;
            for (int x = x0; x <= x1; x++)
            {
                float cx = (x + 0.5f) * cw;
                float srcX = cx, srcY = cy; // de onde amostrar (distorção)
                float boost = 0, scramble = 0, reveal = 0;

                if (cursorLayer)
                {
                    float dx = cx - _sx, dy = cy - _sy;
                    float d = MathF.Sqrt(dx * dx + dy * dy);
                    if (d < radius)
                    {
                        float u = d / radius;
                        if (mode == MouseMode.Glow)
                        {
                            float s = 1 - u;
                            float k = s * s * (3 - 2 * s) * _presence; // smoothstep: centro cheio, borda suave
                            boost += k;
                            scramble += k * 0.25f;
                            reveal += k * 1.4f;
                        }
                        else // Lens
                        {
                            // Amostra mais perto do centro => conteúdo ampliado; contínuo na borda (u=1).
                            float f = 0.3f + 0.7f * u * u;
                            f = 1 + (f - 1) * _presence;
                            srcX = _sx + dx * f;
                            srcY = _sy + dy * f;
                            float rim = (u - 0.94f) * 16f;
                            float rimGlow = MathF.Exp(-rim * rim);
                            boost += _presence * (0.8f * rimGlow + 0.25f);
                            reveal += _presence * (1.6f * rimGlow + 0.22f); // borda nítida + leve "vidro" dentro
                        }
                    }
                }

                foreach (var r in _ripples)
                {
                    float age = t - r.Born;
                    float dx = cx - r.X, dy = cy - r.Y;
                    float d = MathF.Sqrt(dx * dx + dy * dy);
                    float diff = (d - RippleRadius(age, radius)) / rippleWidth;
                    if (diff is < -3f or > 3f) continue;
                    float life = 1 - age / RippleLife;
                    float wave = r.Strength * life * MathF.Exp(-diff * diff);
                    boost += wave * 1.2f;
                    scramble += wave * 0.35f;
                    reveal += wave * 1.5f;
                    if (d > 0.001f)
                    {
                        // Empurra o conteúdo para fora na crista da onda.
                        float push = wave * cw * 1.6f;
                        srcX -= dx / d * push;
                        srcY -= dy / d * push;
                    }
                }

                if (boost < 0.01f && reveal < 0.01f && srcX == cx && srcY == cy) continue;

                int sx = (int)(srcX / cw), sy = (int)(srcY / ch);
                char c = ' ';
                uint color = 0;
                if ((uint)sx < (uint)cols && (uint)sy < (uint)rows)
                {
                    int s = sy * cols + sx;
                    c = _snapChars[s];
                    color = _snapColors[s];
                }

                int i = y * cols + x;
                if (c == ' ')
                {
                    // Área vazia: revela "código escondido" sob a luz.
                    float amount = Math.Min(1f, reveal * 0.75f + boost * 0.25f);
                    if (amount > 0.08f && Rand() < amount)
                    {
                        canvas.Chars[i] = Noise[(int)(Rand() * Noise.Length)];
                        canvas.Colors[i] = ColorUtil.Lerp(ColorUtil.Scale(accent, 0.3f + 0.5f * amount), 0xFFFFFF, amount * amount * 0.5f);
                    }
                    else
                    {
                        canvas.Chars[i] = ' ';
                    }
                    continue;
                }

                if (Rand() < scramble) c = Noise[(int)(Rand() * Noise.Length)];
                canvas.Chars[i] = c;
                canvas.Colors[i] = ColorUtil.Lerp(color, 0xFFFFFF, Math.Min(1f, boost) * 0.7f);
            }
        }
    }

    private static float Distance(float ax, float ay, float bx, float by)
    {
        float dx = ax - bx, dy = ay - by;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private float Rand()
    {
        uint s = _seed;
        s ^= s << 13;
        s ^= s >> 17;
        s ^= s << 5;
        _seed = s;
        return (s >> 8) * (1f / 16777216f);
    }
}
