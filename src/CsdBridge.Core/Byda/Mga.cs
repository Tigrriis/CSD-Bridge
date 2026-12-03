using System;

namespace CsdBridge.Core.Byda
{
    /// <summary>The datum a drawing's MGA coordinates are in.</summary>
    public enum MgaDatum
    {
        /// <summary>GDA94 (MGA94): what the asset owners' plans are in.</summary>
        Gda94,

        /// <summary>GDA2020 (MGA2020): about 1.5 m north-north-east of GDA94.</summary>
        Gda2020,
    }

    /// <summary>
    /// Map Grid of Australia: latitude and longitude to and from grid coordinates (Krueger
    /// series on the GRS80 ellipsoid, the same for MGA94 and MGA2020), and the shift between
    /// the two datums.
    /// </summary>
    public static class Mga
    {
        private const double A = 6378137.0;
        private const double F = 1 / 298.257222101;
        private const double K0 = 0.9996;
        private const double FalseEasting = 500000;
        private const double FalseNorthing = 10000000;

        /// <summary>The MGA zone a longitude is in (zone 55 is 144° to 150° east).</summary>
        public static int ZoneFor(double longitude) => (int)Math.Floor((longitude + 180) / 6) + 1;

        public static double CentralMeridian(int zone) => zone * 6 - 183;

        /// <summary>Grid coordinates of a latitude and longitude, in degrees, in the given zone.</summary>
        public static void FromGeographic(double latitude, double longitude, int zone, out double easting, out double northing)
        {
            double n = F / (2 - F);
            double radius = A / (1 + n) * (1 + n * n / 4 + n * n * n * n / 64);
            double a1 = n / 2 - 2 * n * n / 3 + 5 * n * n * n / 16;
            double a2 = 13 * n * n / 48 - 3 * n * n * n / 5;
            double a3 = 61 * n * n * n / 240;

            double phi = Radians(latitude);
            double lambda = Radians(longitude - CentralMeridian(zone));
            double e = Math.Sqrt(F * (2 - F));
            double t = Math.Sinh(Atanh(Math.Sin(phi)) - e * Atanh(e * Math.Sin(phi)));
            double xi = Math.Atan2(t, Math.Cos(lambda));
            double eta = Atanh(Math.Sin(lambda) / Math.Sqrt(1 + t * t));

            easting = FalseEasting + K0 * radius * (eta
                + a1 * Math.Cos(2 * xi) * Math.Sinh(2 * eta)
                + a2 * Math.Cos(4 * xi) * Math.Sinh(4 * eta)
                + a3 * Math.Cos(6 * xi) * Math.Sinh(6 * eta));
            northing = FalseNorthing + K0 * radius * (xi
                + a1 * Math.Sin(2 * xi) * Math.Cosh(2 * eta)
                + a2 * Math.Sin(4 * xi) * Math.Cosh(4 * eta)
                + a3 * Math.Sin(6 * xi) * Math.Cosh(6 * eta));
        }

        /// <summary>Latitude and longitude, in degrees, of grid coordinates in the given zone.</summary>
        public static void ToGeographic(double easting, double northing, int zone, out double latitude, out double longitude)
        {
            double n = F / (2 - F);
            double radius = A / (1 + n) * (1 + n * n / 4 + n * n * n * n / 64);
            double b1 = n / 2 - 2 * n * n / 3 + 37 * n * n * n / 96;
            double b2 = n * n / 48 + n * n * n / 15;
            double b3 = 17 * n * n * n / 480;

            double xi = (northing - FalseNorthing) / (K0 * radius);
            double eta = (easting - FalseEasting) / (K0 * radius);
            double xi0 = xi
                - b1 * Math.Sin(2 * xi) * Math.Cosh(2 * eta)
                - b2 * Math.Sin(4 * xi) * Math.Cosh(4 * eta)
                - b3 * Math.Sin(6 * xi) * Math.Cosh(6 * eta);
            double eta0 = eta
                - b1 * Math.Cos(2 * xi) * Math.Sinh(2 * eta)
                - b2 * Math.Cos(4 * xi) * Math.Sinh(4 * eta)
                - b3 * Math.Cos(6 * xi) * Math.Sinh(6 * eta);

            // Conformal latitude, then the geodetic latitude by iteration.
            double chi = Math.Asin(Math.Sin(xi0) / Math.Cosh(eta0));
            double e = Math.Sqrt(F * (2 - F));
            double phi = chi;
            for (int i = 0; i < 8; i++)
            {
                phi = Math.Asin(Math.Tanh(Atanh(Math.Sin(chi)) + e * Atanh(e * Math.Sin(phi))));
            }

            latitude = Degrees(phi);
            longitude = CentralMeridian(zone) + Degrees(Math.Atan2(Math.Sinh(eta0), Math.Cos(xi0)));
        }

        /// <summary>
        /// GDA94 latitude and longitude to GDA2020, by the national seven-parameter
        /// transformation (ICSM, GDA2020 Technical Manual). Good to a few centimetres.
        /// </summary>
        public static void Gda94ToGda2020(double latitude, double longitude, out double latitude2020, out double longitude2020)
        {
            const double tx = 0.06155, ty = -0.01087, tz = -0.04019;
            const double scale = -0.009994e-6;
            double rx = Radians(-0.0394924 / 3600), ry = Radians(-0.0327221 / 3600), rz = Radians(-0.0328979 / 3600);

            double e2 = F * (2 - F);
            double phi = Radians(latitude), lambda = Radians(longitude);
            double nu = A / Math.Sqrt(1 - e2 * Math.Sin(phi) * Math.Sin(phi));
            double x = nu * Math.Cos(phi) * Math.Cos(lambda);
            double y = nu * Math.Cos(phi) * Math.Sin(lambda);
            double z = nu * (1 - e2) * Math.Sin(phi);

            // Coordinate-frame rotation, small angles.
            double x2 = tx + (1 + scale) * (x + rz * y - ry * z);
            double y2 = ty + (1 + scale) * (-rz * x + y + rx * z);
            double z2 = tz + (1 + scale) * (ry * x - rx * y + z);

            double p = Math.Sqrt(x2 * x2 + y2 * y2);
            double phi2 = Math.Atan2(z2, p * (1 - e2));
            for (int i = 0; i < 6; i++)
            {
                double nu2 = A / Math.Sqrt(1 - e2 * Math.Sin(phi2) * Math.Sin(phi2));
                phi2 = Math.Atan2(z2 + e2 * nu2 * Math.Sin(phi2), p);
            }

            latitude2020 = Degrees(phi2);
            longitude2020 = Degrees(Math.Atan2(y2, x2));
        }

        /// <summary>
        /// How far MGA2020 coordinates are from MGA94 coordinates at a place (about 0.4 m east
        /// and 1.4 m north in Tasmania). It changes by millimetres across a site, so one shift
        /// serves a whole plan.
        /// </summary>
        public static void Gda94ToGda2020Shift(double easting, double northing, int zone, out double dEasting, out double dNorthing)
        {
            ToGeographic(easting, northing, zone, out double lat, out double lon);
            Gda94ToGda2020(lat, lon, out double lat2, out double lon2);
            FromGeographic(lat2, lon2, zone, out double e2, out double n2);
            dEasting = e2 - easting;
            dNorthing = n2 - northing;
        }

        private static double Radians(double degrees) => degrees * Math.PI / 180;

        private static double Degrees(double radians) => radians * 180 / Math.PI;

        // Math.Atanh is not in .NET Standard 2.0.
        private static double Atanh(double x) => 0.5 * Math.Log((1 + x) / (1 - x));
    }
}
