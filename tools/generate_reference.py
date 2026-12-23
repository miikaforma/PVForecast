"""Generates the reference values the C# model is tested against, using pvlib and FMI's own package.

    pip install pvlib==0.16.2 fmi-pv-forecaster==0.1.5
    python tools/generate_reference.py PVForecast.Tests/Fixtures/reference.json
"""
import json
import sys

import numpy as np
import pandas as pd
import pvlib
from fmi_pv_forecaster.helpers import (
    default_parameters, irradiance_transpositions, output_estimator, panel_temperature_estimator, reflection_estimator)

LAT, LON = 61.5, 23.75
rng = np.random.default_rng(1)

times = pd.DatetimeIndex(sorted(
    pd.Timestamp("2026-01-01", tz="UTC") + pd.to_timedelta(rng.uniform(0, 365 * 1440, 1500), unit="min"))).floor("s")
solar = pvlib.solarposition.get_solarposition(times, LAT, LON, method="nrel_numpy")

cases = []
for slope, azimuth in [(0, 180), (15, 90), (30, 180), (45, 235), (90, 0)]:
    up = times[(solar.apparent_zenith < 89).values]
    index = pd.DatetimeIndex(sorted(rng.choice(up, 60, replace=False)), tz="UTC")
    dni = np.where(rng.random(60) < 0.25, 0, rng.uniform(0, 900, 60))
    zenith = pvlib.solarposition.get_solarposition(index, LAT, LON).apparent_zenith.values
    dhi = rng.uniform(1, 400, 60)
    df = pd.DataFrame({
        "dni": dni, "dhi": dhi, "ghi": dhi + dni * np.cos(np.radians(zenith)),
        "T": rng.uniform(-25, 30, 60), "wind": rng.uniform(0, 15, 60), "albedo": rng.uniform(0.1, 0.8, 60)}, index=index)
    inputs = df.copy()
    df = irradiance_transpositions.irradiance_df_to_poa_df(df, LAT, LON, slope, azimuth)
    df = reflection_estimator.add_reflection_corrected_poa_components_to_df(df, LAT, LON, slope, azimuth)
    df = reflection_estimator.add_reflection_corrected_poa_to_df(df)
    df = panel_temperature_estimator.add_estimated_panel_temperature(df)
    df = output_estimator.add_output_to_df(df)
    for t, row in df.iterrows():
        cases.append({
            "time": t.isoformat(), "slope": slope, "azimuth": azimuth,
            **{k: float(inputs.loc[t, k]) for k in ["ghi", "dni", "dhi", "albedo", "T", "wind"]},
            "irradiance": float(row.poa_ref_cor), "moduleTemperature": float(row.module_temp), "powerW": float(row.output)})

json.dump({
    "latitude": LAT, "longitude": LON, "panelHeight": default_parameters.panel_elevation, "peakPowerW": 1000,
    "sun": [{"time": t.isoformat(), "zenith": float(r.zenith), "apparentZenith": float(r.apparent_zenith),
             "azimuth": float(r.azimuth)} for t, r in solar.iterrows()],
    "panels": cases}, open(sys.argv[1], "w"), indent=0)
