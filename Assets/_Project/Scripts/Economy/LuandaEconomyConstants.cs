namespace Quadradinho.Economy
{
    /// <summary>
    /// Authoritative Luanda 2026 economic constants (pure C# for UGS Cloud Code portability).
    /// </summary>
    public static class LuandaEconomyConstants
    {
        // Official ANTT taxi fare (up to 16 km).
        public const decimal FarePerPassengerKz = 300m;

        // Official IRDP June 2026 fuel prices in Angola (Diesel ~40% costlier than Petrol).
        public const decimal PetrolPricePerLiterKz = 300m;
        public const decimal DieselPricePerLiterKz = 420m;

        // Standard daily crew/owner benchmark (220 km urban day).
        public const decimal DefaultPatraoDailyClosureKz = 50000m;
        public const decimal DefaultLotadorDailyCostKz = 3000m;
        public const double ReferenceDailyDistanceKm = 220.0;

        // Toyota Hiace H200 benchmark urban consumption (L/100 km).
        public const double Hiace2KdDieselUrbanLitersPer100Km = 11.5;
        public const double Hiace2TrPetrolUrbanLitersPer100Km = 14.5;
        public const double HiaceTankCapacityLiters = 70.0;

        public static decimal GetFuelPricePerLiterKz(FuelType fuelType)
        {
            return fuelType == FuelType.Diesel ? DieselPricePerLiterKz : PetrolPricePerLiterKz;
        }
    }
}
