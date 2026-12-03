using UnityEngine;

namespace Acurati.DynamicSky {
    /// <summary>
    /// A body's light through the air, kept: <see cref="SkyAtmosphere.Transmittance"/> integrates 64 steps on the CPU, and
    /// most frames ask again for the elevation, haze and air of the last one (only the clouds have moved).
    /// </summary>
    struct SkyTransmittanceMemo {
        float _sinElevation, _haze, _airHaze, _density, _ozone, _altitude;
        bool _known;
        Vector3 _transmittance;

        public Vector3 Of(in SkyAtmosphere air, float sinElevation, float haze) {
            if (!_known || sinElevation != _sinElevation || haze != _haze || air.Haze != _airHaze || air.AirDensity != _density
                || air.Ozone != _ozone || air.ObserverAltitude != _altitude) {
                _sinElevation = sinElevation;
                _haze = haze;
                _airHaze = air.Haze;
                _density = air.AirDensity;
                _ozone = air.Ozone;
                _altitude = air.ObserverAltitude;
                _transmittance = air.Transmittance(sinElevation, haze);
                _known = true;
            }
            return _transmittance;
        }
    }
}
