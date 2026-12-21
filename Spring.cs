using System;

namespace Ilot
{
    /// Ressort physique (idée reprise de WinIsland) : F = -k·x - c·v, intégration d'Euler semi-implicite.
    public sealed class Spring
    {
        public double Target { get; set; }
        public double Current { get; private set; }
        public double Stiffness { get; set; } = 360;
        public double Damping { get; set; } = 28;
        private double _velocity;

        public Spring(double start) { Current = Target = start; }

        public bool AtRest => Current == Target && _velocity == 0;

        public double Update(double dt)
        {
            if (dt > 0.05) dt = 0.05;
            double x = Current - Target;
            double a = -Stiffness * x - Damping * _velocity;
            _velocity += a * dt;
            Current += _velocity * dt;
            if (Math.Abs(Current - Target) < 0.3 && Math.Abs(_velocity) < 0.5)
            {
                Current = Target;
                _velocity = 0;
            }
            return Current;
        }
    }
}
