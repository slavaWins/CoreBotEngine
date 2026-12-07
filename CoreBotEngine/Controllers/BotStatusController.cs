using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Messengers;
using Microsoft.AspNetCore.Mvc;
using Winscore.Contracts;

namespace CoreBotEngine.Controllers
{
    public class BotStatusResponse
    {
        public bool TelegramEnabled { get; set; }
        public bool VkEnabled { get; set; }
        public int UsersTotal { get; set; }
    }

    /// <summary> Проверка что сервис жив: GET /bot/status/index </summary>
    [ApiController]
    [Route("bot/[controller]/[action]")]
    public class StatusController(MessengerHub hub, BotUserRepository users) : ControllerBase
    {
        [HttpGet]
        public async Task<ResponseContract<BotStatusResponse>> Index()
        {
            return new(new BotStatusResponse
            {
                TelegramEnabled = hub.Get(EMessenger.Telegram).IsEnabled,
                VkEnabled = hub.Get(EMessenger.Vk).IsEnabled,
                UsersTotal = await users.GetDbSet().CountAsync(),
            });
        }
    }
}
