namespace Quadradinho.Economy
{
    /// <summary>
    /// Type of workshop available in Luanda for vehicle maintenance.
    /// Tactical choice: cheap+fast vs. quality+warranty.
    /// </summary>
    public enum WorkshopType
    {
        /// <summary>Estalagem / Viana KM 22 — cheap, fast, lower durability, inspection risk.</summary>
        Informal = 0,
        /// <summary>CFAO Mobility / Toyota de Angola / MForce / Caetano / Daimic — expensive, slower, original parts, "motor selado".</summary>
        Official = 1
    }

    /// <summary>
    /// Passenger AI profile that determines boarding priority weighting.
    /// </summary>
    public enum PassengerProfile
    {
        /// <summary>Prioritises AC and vehicle cleanliness.</summary>
        HeatSensitive = 0,
        /// <summary>Prioritises the first available vehicle regardless of quality.</summary>
        Rush = 1,
        /// <summary>Prioritises the cheapest fare; avoids premium surcharges.</summary>
        Budget = 2
    }

    /// <summary>
    /// Role within the two-person crew of a collective taxi.
    /// </summary>
    public enum CrewRole
    {
        /// <summary>Motorista — drives the vehicle, receives 65% of crew remainder.</summary>
        Driver = 0,
        /// <summary>Cobrador — operates the sliding door, collects fares, receives 35% of crew remainder.</summary>
        Conductor = 1
    }

    /// <summary>
    /// Mandatory compliance items for licensed operation in Luanda.
    /// </summary>
    public enum ComplianceItemType
    {
        /// <summary>Projecto POT / GPL — Activity + Vehicle licensing (ANTT).</summary>
        POT_License = 0,
        /// <summary>Imposto sobre Veículos Motorizados (AGT annual tax).</summary>
        IVM_Tax = 1,
        /// <summary>Seguro Obrigatório de Responsabilidade Civil (ARSEG).</summary>
        SORCA_Insurance = 2,
        /// <summary>Inspecção Técnica Periódica.</summary>
        TechnicalInspection = 3
    }

    /// <summary>
    /// Maintenance category for repair quotes and wear tracking.
    /// </summary>
    public enum MaintenanceCategory
    {
        Engine = 0,
        Suspension = 1,
        Brakes = 2,
        AirConditioning = 3,
        Body = 4,
        Electrical = 5,
        Tyres = 6
    }
}
