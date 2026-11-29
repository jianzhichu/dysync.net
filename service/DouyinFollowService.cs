using ClockSnowFlake;
using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.model.response;
using dy.net.repository;
using SqlSugar;

namespace dy.net.service
{
    public enum AddFollowResult
    {
        Added,
        AlreadyExists,
        Failed
    }

    public class DouyinFollowService
    {

        private readonly DouyinFollowRepository _followRepository;

        public DouyinFollowService(DouyinFollowRepository followRepository)
        {
            _followRepository = followRepository;
        }



        public async Task<List<DouyinFollowGroupDto>> GetGroupByCookieAsync()
        {
            return await _followRepository.GetDouyinFollowGroup();
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="followed"></param>
        /// <returns></returns>
        public async Task<bool> AddAsync(DouyinFollowed followed)
        {
            return await TryAddAsync(followed) == AddFollowResult.Added;
        }

        public async Task<AddFollowResult> TryAddAsync(DouyinFollowed followed)
        {
            var foll = await _followRepository.GetFirstAsync(x => x.SecUid == followed.SecUid && x.mySelfId == followed.mySelfId);
            if (foll != null)
            {
                return AddFollowResult.AlreadyExists;
            }
            followed.Id = IdGener.GetLong().ToString();
            followed.LastSyncTime = DateTime.UtcNow;
            followed.IsNoFollowed = true;
            return await _followRepository.InsertAsync(followed)
                ? AddFollowResult.Added
                : AddFollowResult.Failed;
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        public async Task<(List<DouyinFollowed> list, int totalCount)> GetPagedAsync(FollowRequestDto dto)
        {
            return await _followRepository.GetPagedAsync(dto);
        }

        /// <summary>
        /// 获取所有手动添加的非关注者
        /// </summary>
        /// <returns></returns>
        public async Task<List<DouyinFollowed>> GetHandFollows()
        {
            return await _followRepository.GetListAsync(x => x.IsNoFollowed);
        }
        /// <summary>
        /// 导入非关注
        /// </summary>
        /// <param name="douyinFolloweds"></param>
        /// <returns></returns>
        public async Task<bool> AddHandFollows(List<DouyinFollowed> douyinFolloweds)
        {
            if (douyinFolloweds == null || !douyinFolloweds.Any()) return false;

            var ids = douyinFolloweds.Select(x => x.Id).Distinct().ToList();
            var existingFolloweds = await _followRepository.GetListAsync(x => ids.Contains(x.Id));

            var toAddList = douyinFolloweds
                .Where(x => !existingFolloweds.Any(e => e.Id == x.Id))
                .ToList();

            // 批量更新：先整理需要更新的实体
            var toUpdateEntities = new List<DouyinFollowed>();
            foreach (var updateItem in douyinFolloweds)
            {
                var existingItem = existingFolloweds.FirstOrDefault(e => e.Id == updateItem.Id);
                if (existingItem != null)
                {
                    toUpdateEntities.Add(updateItem);
                }
            }

            int operateCount = 0;
            // 批量新增
            if (toAddList.Any())
            {
                operateCount += await _followRepository.InsertRangeAsync(toAddList);
            }
            // 批量更新
            if (toUpdateEntities.Any())
            {
                await _followRepository.UpdateRangeAsync(toUpdateEntities);
                operateCount += toUpdateEntities.Count;
            }

            return operateCount > 0;
        }
        /// <summary>
        /// 
        /// </summary>
        /// <param name="followInfos"></param>
        /// <param name="ck"></param>
        /// <returns></returns>
        public async Task<(int add, int update, bool succ)> Sync(List<FollowingsItem> followInfos, DouyinCookie ck)
        {
            return await _followRepository.Sync(followInfos, ck);
        }

        public async Task<DouyinFollowed> GetByUperId(string uperId, string myUid)
        {
            return await _followRepository.GetBySecUId(uperId, myUid);
        }

        public async Task<DouyinFollowed> GetAuthorProfileAsync(string uperId, string uperName)
        {
            if (!string.IsNullOrWhiteSpace(uperId))
            {
                var byId = await _followRepository.GetFirstAsync(x => x.UperId == uperId);
                if (byId != null) return byId;
            }

            if (!string.IsNullOrWhiteSpace(uperName))
            {
                return await _followRepository.GetFirstAsync(x => x.UperName == uperName);
            }

            return null;
        }

        internal async Task<List<DouyinFollowed>> GetByUperIds(IEnumerable<string> uperIds, string myUid)
        {
            var ids = uperIds?
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct()
                .ToList() ?? new List<string>();

            if (!ids.Any() || string.IsNullOrWhiteSpace(myUid))
            {
                return new List<DouyinFollowed>();
            }

            return await _followRepository.GetListAsync(x => x.mySelfId == myUid && ids.Contains(x.UperId));
        }

        /// <summary>
        /// 打开或关闭同步
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        public async Task<bool> OpenOrCloseSync(FollowUpdateDto dto)
        {

            var followdOpendCount = await _followRepository.CountAsync(x => x.FullSync);
            if (followdOpendCount > 20 && dto.FullSync)
            {
                //throw new Exception("抱歉，为了减少被风控的可能，关注列表最多同时开启20个全量同步");
                Serilog.Log.Information("为了减少被风控的可能，尽量不要同时开启这么多，虽然没限制！！！");
            }

            var followed = await _followRepository.GetByIdAsync(dto.Id);
            if (followed != null)
            {
                followed.OpenSync = dto.OpenSync;
                followed.FullSync = dto.OpenSync && dto.FullSync;
                followed.SavePath = dto.SavePath;
                followed.DownloadOriginalQuality = dto.DownloadOriginalQuality;
                return await _followRepository.Update(followed);
            }
            return false;
        }



        public async Task<bool> DeleteFollow(FollowUpdateDto dto)
        {
            return await _followRepository.DeleteByIdAsync(dto.Id);
        }


        /// <summary>
        /// 打开或关闭同步
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        public async Task<bool> OpenOrCloseFullSync(FollowUpdateDto dto)
        {
            return await OpenOrCloseSync(dto);
        }

        /// <summary>
        /// 获取需要同步的关注列表
        /// </summary>
        /// <returns></returns>
        public async Task<List<DouyinFollowed>> GetSyncFollows(string userUserId)
        {
            return await _followRepository.GetSyncFollows(userUserId);
        }

    }
}
