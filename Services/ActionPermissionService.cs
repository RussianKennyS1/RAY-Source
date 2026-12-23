
namespace RAY.Services;

public enum ActionPermission
{
    Allowed,
    RequiresConfirmation,
    Denied
}

public sealed class ActionPermissionService
{
    public ActionPermission Evaluate(RayCommand command)
    {
        return command.Type switch
        {
            // Запуск и открытие
            RayCommandType.LaunchApplication =>
                ActionPermission.Allowed,

            RayCommandType.OpenFolder =>
                ActionPermission.Allowed,

            RayCommandType.OpenWebsite =>
                ActionPermission.Allowed,

            // Управление окнами
            RayCommandType.SwitchToWindow =>
                ActionPermission.Allowed,

            RayCommandType.MinimizeWindow =>
                ActionPermission.Allowed,

            RayCommandType.MaximizeWindow =>
                ActionPermission.Allowed,

            // Закрытие окна
            RayCommandType.CloseWindow =>
                ActionPermission.RequiresConfirmation,

            // Полное завершение приложения
            RayCommandType.ExitApplication =>
                ActionPermission.RequiresConfirmation,

            // Неизвестные действия запрещены
            _ => ActionPermission.Denied
        };
    }
}
