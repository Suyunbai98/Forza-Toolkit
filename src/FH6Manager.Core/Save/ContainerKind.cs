namespace FH6Manager.Core.Save;

public enum ContainerKind
{
    Unknown = 0,
    Profile,          // User_<id>
    Tuning,           // Tuning_<car>_<ts>
    Livery,           // Livery_<car>_<ts>
    BaseLivery,       // BaseLivery_<car>_m<slot>_<ts>
    SoulBoundLivery,  // SoulBoundLivery_<car>_<ts>
    Estate,
    SaveVersion,
    InputTranslation,
}
