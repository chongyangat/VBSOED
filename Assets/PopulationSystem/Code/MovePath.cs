using System;
using UnityEngine;

// 标记该类可以被序列化，以便在Unity编辑器中显示和编辑其字段
[Serializable]
public class MovePath : MonoBehaviour
{
    // 隐藏字段，使其在Unity编辑器中不可见，但仍然可以序列化
    [HideInInspector]
    [SerializeField]
    public Vector3 finishPos; // 目标位置

    [SerializeField]
    public int w; // 路径索引

    [SerializeField]
    public int targetPoint; // 当前目标点索引

    [SerializeField]
    public int targetPointsTotal; // 总目标点数

    [SerializeField]
    public string animName; // 动画名称

    [SerializeField]
    public float moveSpeed; // 移动速度

    [SerializeField]
    public bool loop; // 是否循环

    [SerializeField]
    public bool forward; // 是否向前移动

    [SerializeField]
    public GameObject walkPath; // 路径对象

    // 初始化移动路径
    public void MyStart(int _w, int _i, string anim, bool _loop, bool _forward, float _moveSpeed)
    {
        forward = _forward;
        moveSpeed = _moveSpeed;
        WalkPath component = walkPath.GetComponent<WalkPath>(); // 获取路径组件
        w = _w;
        targetPointsTotal = component.getPointsTotal(0) - 2; // 获取总目标点数
        loop = _loop;
        animName = anim;
        if (loop)
        {
            if (_i < targetPointsTotal && _i > 0)
            {
                if (forward)
                {
                    targetPoint = _i + 1;
                    finishPos = component.getNextPoint(w, _i + 1); // 获取下一个目标点
                }
                else
                {
                    targetPoint = _i;
                    finishPos = component.getNextPoint(w, _i); // 获取当前目标点
                }
            }
            else if (forward)
            {
                targetPoint = 1;
                finishPos = component.getNextPoint(w, 1); // 获取第一个目标点
            }
            else
            {
                targetPoint = targetPointsTotal;
                finishPos = component.getNextPoint(w, targetPointsTotal); // 获取最后一个目标点
            }
        }
        else if (forward)
        {
            targetPoint = _i + 1;
            finishPos = component.getNextPoint(w, _i + 1); // 获取下一个目标点
        }
        else
        {
            targetPoint = _i;
            finishPos = component.getNextPoint(w, _i); // 获取当前目标点
        }
    }

    // 在游戏开始时调用
    private void Start()
    {
        Vector3 worldPosition = new Vector3(finishPos.x, base.transform.position.y, finishPos.z);
        base.transform.LookAt(worldPosition); // 使对象朝向目标位置
        GetComponent<Animator>().CrossFade(animName, 0.1f, 0, UnityEngine.Random.Range(0f, 1f)); // 播放动画
        if (animName == "walk")
        {
            GetComponent<Animator>().speed = moveSpeed * 1.2f; // 设置行走速度
        }
        else if (animName == "run")
        {
            GetComponent<Animator>().speed = moveSpeed / 3f; // 设置跑步速度
        }
    }

    // 每帧更新时调用
    private void Update()
    {
        if (Physics.Raycast(base.transform.position + new Vector3(0f, 2f, 0f), -base.transform.up, out var hitInfo))
        {
            finishPos.y = hitInfo.point.y; // 更新目标位置的Y坐标
            base.transform.position = new Vector3(base.transform.position.x, hitInfo.point.y, base.transform.position.z); // 更新对象位置的Y坐标
        }
        Vector3 vector = new Vector3(finishPos.x, base.transform.position.y, finishPos.z);
        WalkPath component = walkPath.GetComponent<WalkPath>();
        if (Vector3.Distance(base.transform.position, finishPos) < 0.2f && animName == "walk" && (loop || (!loop && targetPoint > 0 && targetPoint < targetPointsTotal)))
        {
            if (forward)
            {
                vector = ((targetPoint >= targetPointsTotal) ? component.getNextPoint(w, 0) : component.getNextPoint(w, targetPoint + 1)); // 获取下一个目标点
                vector.y = base.transform.position.y;
            }
            else
            {
                vector = ((targetPoint <= 0) ? component.getNextPoint(w, targetPointsTotal) : component.getNextPoint(w, targetPoint - 1)); // 获取上一个目标点
                vector.y = base.transform.position.y;
            }
        }
        if (Vector3.Distance(base.transform.position, finishPos) < 0.5f && animName == "run" && (loop || (!loop && targetPoint > 0 && targetPoint < targetPointsTotal)))
        {
            if (forward)
            {
                vector = ((targetPoint >= targetPointsTotal) ? component.getNextPoint(w, 0) : component.getNextPoint(w, targetPoint + 1)); // 获取下一个目标点
                vector.y = base.transform.position.y;
            }
            else
            {
                vector = ((targetPoint <= 0) ? component.getNextPoint(w, targetPointsTotal) : component.getNextPoint(w, targetPoint - 1)); // 获取上一个目标点
                vector.y = base.transform.position.y;
            }
        }
        Vector3 vector2 = vector - base.transform.position;
        if (vector2 != Vector3.zero)
        {
            Quaternion rotation = Quaternion.identity;
            if (animName == "walk")
            {
                rotation = Quaternion.Lerp(base.transform.rotation, Quaternion.LookRotation(vector2), Time.deltaTime * 4f * moveSpeed); // 平滑旋转到目标方向
            }
            else if (animName == "run")
            {
                rotation = Quaternion.Lerp(base.transform.rotation, Quaternion.LookRotation(vector2), Time.deltaTime * 1.3f * moveSpeed); // 平滑旋转到目标方向
            }
            base.transform.rotation = rotation;
        }
        if (base.transform.position != finishPos)
        {
            base.transform.position = Vector3.MoveTowards(base.transform.position, finishPos, Time.deltaTime * 1f * moveSpeed); // 移动到目标位置
        }
        else if (base.transform.position == finishPos && forward)
        {
            if (targetPoint != targetPointsTotal)
            {
                targetPoint++;
                finishPos = component.getNextPoint(w, targetPoint); // 更新目标点
            }
            else if (targetPoint == targetPointsTotal)
            {
                if (loop)
                {
                    finishPos = component.getStartPoint(w); // 循环到起点
                    targetPoint = 0;
                }
                else
                {
                    component.SpawnOnePeople(w, forward, moveSpeed); // 生成新的对象
                    UnityEngine.Object.Destroy(base.gameObject); // 销毁当前对象
                }
            }
        }
        else
        {
            if (!(base.transform.position == finishPos) || forward)
            {
                return;
            }
            if (targetPoint > 0)
            {
                targetPoint--;
                finishPos = component.getNextPoint(w, targetPoint); // 更新目标点
            }
            else if (targetPoint == 0)
            {
                if (loop)
                {
                    finishPos = component.getNextPoint(w, targetPointsTotal); // 循环到最后一个点
                    targetPoint = targetPointsTotal;
                }
                else
                {
                    component.SpawnOnePeople(w, forward, moveSpeed); // 生成新的对象
                    UnityEngine.Object.Destroy(base.gameObject); // 销毁当前对象
                }
            }
        }
    }
}